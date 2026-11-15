// File: ModelAliasAndScriptedToolCallTests.cs
// Tests for the two additions agent.invoke needs from the LLM Gateway: logical model aliases resolved by
// routing (real DefaultModelRoutingPolicy over the real configuration-backed table provider), and the
// scripted tool-calling behaviour of FakeLlmProviderClient, which must not change anything for a request
// that offers no tools.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

/// <summary>Alias routing and scripted tool calls.</summary>
public sealed class ModelAliasAndScriptedToolCallTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    /// <summary>Builds the real routing policy over configured default and alias chains, including a tenant-specific alias override.</summary>
    /// <param name="client">The fake provider the policy routes to.</param>
    /// <returns>The policy.</returns>
    private static DefaultModelRoutingPolicy BuildPolicy(FakeLlmProviderClient client)
    {
        var options = new LlmRoutingOptions();
        options.DefaultChainsByComplexityHint["default"] = new List<RoutingCandidateOptions> { new("fake", "default-model") };
        options.ModelAliases["reasoning"] = new List<RoutingCandidateOptions> { new("fake", "reasoning-model") };
        options.TenantModelAliases[Tenant.ToString()] = new Dictionary<string, List<RoutingCandidateOptions>>
        {
            ["reasoning"] = new() { new("fake", "tenant-reasoning-model") }
        };
        return new DefaultModelRoutingPolicy(
            new ConfigurationTenantRoutingTableProvider(Options.Create(options)),
            new ConfigurableCircuitBreakerGate(),
            new FixedProviderRegistry(client),
            new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);
    }

    /// <summary>Builds a gateway request for a tenant with an optional alias, tools and message text.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="alias">The model alias, or null.</param>
    /// <param name="tools">The offered tool schemas, or null.</param>
    /// <param name="text">The user message text.</param>
    /// <returns>The request.</returns>
    private static LlmRequest Request(Guid tenant, string? alias, IReadOnlyList<string>? tools = null, string text = "hi") =>
        new(Guid.NewGuid(), tenant, Guid.NewGuid(), "deep-reasoning", new[] { new LlmMessage("user", text) }, ModelAlias: alias, ToolSchemas: tools);

    /// <summary>A null alias keeps today's behaviour: the tenant default route.</summary>
    [Fact]
    public async Task NullAlias_UsesDefaultRoute()
    {
        var route = await BuildPolicy(new FakeLlmProviderClient("fake")).ResolveAsync(Request(Guid.NewGuid(), null));

        Assert.Equal("default-model", route.ModelId);
    }

    /// <summary>An alias is resolved from the platform table, and a tenant's own alias table wins over it.</summary>
    [Fact]
    public async Task Alias_ResolvesFromPlatformTable_AndTenantTableWins()
    {
        var policy = BuildPolicy(new FakeLlmProviderClient("fake"));

        Assert.Equal("reasoning-model", (await policy.ResolveAsync(Request(Guid.NewGuid(), "reasoning"))).ModelId);
        Assert.Equal("tenant-reasoning-model", (await policy.ResolveAsync(Request(Tenant, "reasoning"))).ModelId);
    }

    /// <summary>An unknown alias is refused (deny by default), never passed through as a real model id.</summary>
    [Fact]
    public async Task UnknownAlias_IsRefused()
    {
        await Assert.ThrowsAsync<NoAvailableLlmProviderException>(() =>
            BuildPolicy(new FakeLlmProviderClient("fake")).ResolveAsync(Request(Guid.NewGuid(), "gpt-9-real-model-id")));
    }

    /// <summary>A request with no tools behaves exactly as before: text answer, no tool calls.</summary>
    [Fact]
    public async Task Fake_NoTools_BehavesAsBefore()
    {
        var response = await new FakeLlmProviderClient("fake").CompleteAsync(Request(Tenant, null), default);

        Assert.Null(response.ToolCallsJson);
        Assert.Equal("[fake-response to 1 message(s)]", response.CompletionText);
    }

    /// <summary>With tools offered and no tool result yet, the fake calls the first offered tool deterministically; with a result in the prompt it answers in text.</summary>
    [Fact]
    public async Task Fake_WithTools_CallsFirstToolThenAnswers()
    {
        var tools = new[] { "{\"name\":\"lookup\",\"description\":\"d\",\"input_schema\":{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}},\"required\":[\"q\"]}}" };
        var client = new FakeLlmProviderClient("fake");

        var first = await client.CompleteAsync(Request(Tenant, null, tools), default);
        var second = await client.CompleteAsync(Request(Tenant, null, tools, "[tool-result] x=ok:{}"), default);

        var call = System.Text.Json.JsonDocument.Parse(first.ToolCallsJson!).RootElement[0];
        Assert.Equal("lookup", call.GetProperty("name").GetString());
        Assert.Equal("sample", System.Text.Json.JsonDocument.Parse(call.GetProperty("argumentsJson").GetString()!).RootElement.GetProperty("q").GetString());
        Assert.Null(second.ToolCallsJson);
    }

    /// <summary>A scripted directive can name a tool outside the offered set (to test refusal) and can ask to repeat.</summary>
    [Fact]
    public async Task Fake_Directive_ScriptsTheCall_AndRepeatContinuesAfterResults()
    {
        var tools = new[] { "{\"name\":\"lookup\",\"description\":\"d\",\"input_schema\":{\"type\":\"object\"}}" };
        var client = new FakeLlmProviderClient("fake", allowScriptedToolCalls: true);
        var script = "FAKE_TOOL_CALL: {\"name\":\"other\",\"arguments\":{\"a\":1},\"repeat\":true}";

        var first = await client.CompleteAsync(Request(Tenant, null, tools, script), default);
        var again = await client.CompleteAsync(Request(Tenant, null, tools, script + "\n[tool-result] x=ok:{}"), default);

        Assert.Contains("\"name\":\"other\"", first.ToolCallsJson);
        Assert.Contains("\"name\":\"other\"", again.ToolCallsJson);
    }

    /// <summary>With scripted tool calls off (the default) a directive in the prompt is plain text: the fake calls the first offered tool with placeholders, and still answers in text once a result is present.</summary>
    [Fact]
    public async Task Fake_DirectiveIgnored_WhenScriptedToolCallsOff()
    {
        var tools = new[] { "{\"name\":\"lookup\",\"description\":\"d\",\"input_schema\":{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}},\"required\":[\"q\"]}}" };
        var client = new FakeLlmProviderClient("fake");
        var script = "FAKE_TOOL_CALL: {\"name\":\"other\",\"arguments\":{\"a\":1},\"repeat\":true}";

        var first = await client.CompleteAsync(Request(Tenant, null, tools, script), default);
        var after = await client.CompleteAsync(Request(Tenant, null, tools, script + "\n[tool-result] x=ok:{}"), default);

        Assert.False(client.AllowScriptedToolCalls);
        Assert.Contains("\"name\":\"lookup\"", first.ToolCallsJson);
        Assert.DoesNotContain("other", first.ToolCallsJson);
        Assert.Null(after.ToolCallsJson);
    }
}
