// File: TypedRolesGatewayTests.cs
// Gateway-level tests for typed message roles and typed tool definitions (build-agent-tool-calling, C1, C2,
// C4). They run the REAL LlmGatewayService with the REAL redaction filter in front of the scripted fake
// provider and prove: roles and tool call ids survive redaction; a secret inside a tool RESULT or inside a
// tool call's ARGUMENTS never reaches the provider client; a message flagged sensitive is hard-masked in every
// role; a tool definition with a name no provider accepts (or a repeated one) is refused with no provider
// call and no spend; and the scripted fake treats a typed tool message as a tool result.

using System.Text.Json;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using AgentPlatform.Observability.Application.Services;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

/// <summary>Typed roles, tool arguments, tool results and tool definitions through the real Gateway pipeline.</summary>
public sealed class TypedRolesGatewayTests
{
    private const string Schema = """{"type":"object","properties":{"q":{"type":"string"}}}""";

    /// <summary>Builds the real Gateway over the real redactor and a provider client, recording what reaches the provider.</summary>
    private static (LlmGatewayService Gateway, FakeLlmProviderClient Provider, FixedTenantTokenBudgetGuard Budget) Build(bool allowScripted = false)
    {
        var provider = new FakeLlmProviderClient("fake-primary", allowScriptedToolCalls: allowScripted);
        var budget = new FixedTenantTokenBudgetGuard(BudgetStatus.Ok);
        var gateway = new LlmGatewayService(
            new ObservabilityPromptRedactorAdapter(new DefaultRedactionFilter()),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(provider, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            budget,
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);
        return (gateway, provider, budget);
    }

    /// <summary>Builds a request over typed messages.</summary>
    private static LlmRequest Request(LlmToolDefinition[]? tools, params LlmMessage[] messages) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "deep-reasoning", messages) { Tools = tools };

    /// <summary>Roles, tool calls and the tool call id all survive the redaction step unchanged in shape.</summary>
    [Fact]
    public async Task Roles_ToolCalls_AndCallIds_SurviveRedaction()
    {
        var (gateway, provider, _) = Build();
        var request = Request(
            null,
            new LlmMessage("system", "Be brief."),
            new LlmMessage("user", "Task"),
            new LlmMessage("assistant", "calling", ToolCalls: new[] { new LlmToolCall("c1", "lookup", """{"q":"hello"}""") }),
            new LlmMessage("tool", """{"items":[1]}""", ToolCallId: "c1", IsToolError: true));

        await gateway.CompleteAsync(request, default);

        var seen = provider.ReceivedRequests.Single().Messages;
        Assert.Equal(new[] { "system", "user", "assistant", "tool" }, seen.Select(m => m.Role).ToArray());
        Assert.Equal("c1", seen[2].ToolCalls!.Single().Id);
        Assert.Equal("""{"q":"hello"}""", seen[2].ToolCalls!.Single().ArgumentsJson);
        Assert.Equal("c1", seen[3].ToolCallId);
        Assert.True(seen[3].IsToolError);
        Assert.Equal("""{"items":[1]}""", seen[3].Content);
    }

    /// <summary>A secret inside a tool result and a secret inside a tool call's arguments are masked before the provider client sees them.</summary>
    [Fact]
    public async Task SecretsInToolResults_AndToolArguments_AreRedacted()
    {
        var (gateway, provider, _) = Build();
        var request = Request(
            null,
            new LlmMessage("user", "Task"),
            new LlmMessage("assistant", string.Empty, ToolCalls: new[] { new LlmToolCall("c1", "lookup", """{"q":"mail jane.doe@example.com now"}""") }),
            new LlmMessage("tool", """{"owner":"john.roe@example.com","api_key":"sk-liveSecretValue123"}""", ToolCallId: "c1"));

        await gateway.CompleteAsync(request, default);

        var seen = provider.ReceivedRequests.Single().Messages;
        var arguments = seen[1].ToolCalls!.Single().ArgumentsJson;
        Assert.DoesNotContain("jane.doe@example.com", arguments);
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(arguments).RootElement.ValueKind);
        Assert.DoesNotContain("john.roe@example.com", seen[2].Content);
        Assert.DoesNotContain("sk-liveSecretValue123", seen[2].Content);
    }

    /// <summary>A sensitive-flagged tool message is hard-masked, and a sensitive-flagged assistant message's call arguments are emptied.</summary>
    [Fact]
    public async Task SensitiveFlag_HardMasks_ToolContent_AndAssistantCallArguments()
    {
        var (gateway, provider, _) = Build();
        var request = Request(
            null,
            new LlmMessage("user", "Task"),
            new LlmMessage("assistant", string.Empty, IsSensitive: true, ToolCalls: new[] { new LlmToolCall("c1", "lookup", """{"q":"ACCT 00412 MARGARET OKONKWO"}""") }),
            new LlmMessage("tool", "ACCT 00412 BAL 91,204.18 HOLDER MARGARET OKONKWO", IsSensitive: true, ToolCallId: "c1"));

        await gateway.CompleteAsync(request, default);

        var seen = provider.ReceivedRequests.Single().Messages;
        Assert.Equal("{}", seen[1].ToolCalls!.Single().ArgumentsJson);
        Assert.DoesNotContain("OKONKWO", seen[2].Content);
        Assert.DoesNotContain("91,204.18", seen[2].Content);
    }

    /// <summary>A tool definition with a name no provider accepts is refused: an error response, no provider call, no usage recorded.</summary>
    [Theory]
    [InlineData("has space")]
    [InlineData("dot.name")]
    [InlineData("")]
    public async Task InvalidToolName_IsRefused_WithNoProviderCall_AndNoSpend(string name)
    {
        var (gateway, provider, budget) = Build();

        var response = await gateway.CompleteAsync(
            Request(new[] { new LlmToolDefinition(name, "x", Schema) }, new LlmMessage("user", "go")), default);

        Assert.True(response.IsError);
        Assert.Equal(LlmGatewayService.InvalidToolDefinitionCategory, response.ErrorCategory);
        Assert.Empty(provider.ReceivedRequests);
        Assert.Empty(budget.RecordedCalls);
        Assert.Empty(budget.CheckedCalls);
    }

    /// <summary>A repeated tool name is refused the same way (the model could not tell the tools apart).</summary>
    [Fact]
    public async Task RepeatedToolName_IsRefused_WithNoProviderCall()
    {
        var (gateway, provider, _) = Build();
        var tool = new LlmToolDefinition("lookup", "x", Schema);

        var response = await gateway.CompleteAsync(Request(new[] { tool, tool }, new LlmMessage("user", "go")), default);

        Assert.True(response.IsError);
        Assert.Empty(provider.ReceivedRequests);
    }

    /// <summary>Names at the edges of the pattern (one character, 64 characters, hyphen and underscore) are accepted and reach the provider.</summary>
    [Fact]
    public async Task ValidEdgeNames_ReachTheProvider()
    {
        var (gateway, provider, _) = Build();
        var tools = new[]
        {
            new LlmToolDefinition("a", "x", Schema),
            new LlmToolDefinition(new string('b', 64), "x", Schema),
            new LlmToolDefinition("snake_case-and-dash", "x", Schema)
        };

        var response = await gateway.CompleteAsync(Request(tools, new LlmMessage("user", "go")), default);

        Assert.False(response.IsError);
        Assert.Single(provider.ReceivedRequests);
        Assert.False(LlmToolDefinition.IsValidName(new string('c', 65)));
        Assert.False(LlmToolDefinition.IsValidName("trailing-newline\n"));
    }

    /// <summary>The scripted fake answers in text once a typed tool message is present (tool result seen), exactly as it does for the older text marker.</summary>
    [Fact]
    public async Task ScriptedFake_TreatsTypedToolMessage_AsToolResult()
    {
        var (gateway, _, _) = Build();
        var schemaDoc = """{"name":"lookup","description":"d","input_schema":{"type":"object","properties":{"q":{"type":"string"}},"required":["q"]}}""";
        LlmRequest WithMessages(params LlmMessage[] messages) =>
            new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "deep-reasoning", messages, ToolSchemas: new[] { schemaDoc });

        var first = await gateway.CompleteAsync(WithMessages(new LlmMessage("user", "go")), default);
        var second = await gateway.CompleteAsync(
            WithMessages(
                new LlmMessage("user", "go"),
                new LlmMessage("assistant", string.Empty, ToolCalls: new[] { new LlmToolCall("fake-call-1", "lookup", "{}") }),
                new LlmMessage("tool", """{"ok":true}""", ToolCallId: "fake-call-1")),
            default);

        Assert.NotNull(first.ToolCallsJson);
        Assert.Null(second.ToolCallsJson);
    }

    /// <summary>WithRedactedMessages still insists on one redacted content per message.</summary>
    [Fact]
    public void WithRedactedMessages_RejectsCountMismatch()
    {
        var request = Request(null, new LlmMessage("user", "a"), new LlmMessage("user", "b"));

        Assert.Throws<ArgumentException>(() => request.WithRedactedMessages(new[] { "only one" }));
    }
}
