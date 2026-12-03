// File: RouterStepTests.cs
// Behavioural tests of the Router step executor (build-router-step, 17.1a; ADR 0007 section 6), the REAL AgentRouterNodeExecutor against the real composition root: the real Agent
// Catalog over SQL Server (a router agent with the Classifier / Router template's own schemas, created and published through the real writers by the fixed Maker and Checker of Test
// Main), the real Harness loop with its one repair attempt, the real LLM Gateway pipeline and the real JSON Schema validator. The only double for the model path is the scripted model
// (no provider key exists here). Part 1 uses the real Harness: a valid choice, the schema the model is offered (an enum of the drawn lines), an invented line repaired once, an invented
// line twice, a needs_review answer, an agent that does not fit the shape (no model call), a model error, a reason that is cut and cleaned and never logged. Part 2 swaps in a stub
// Harness (the Harness's own outcomes are proven in AgentHarness.Tests) to prove each outcome the Router maps to the fallback with its cause: model error, timeout, invalid after repair,
// exhausted budget, exhausted iterations, an exception, and that a host cancel is never turned into a fallback.
// Fixed test data only: Test Main, tst- names.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.RouterTestFixtures;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>The agent.router executor: choice, repair, fallback.</summary>
public sealed class RouterStepTests
{
    private sealed class Rig : IAsyncDisposable
    {
        public required World World { get; init; }

        public required AgentRouterNodeExecutor Executor { get; init; }

        public required ScriptedContractProvider Llm { get; init; }

        public required CollectingLoggerProvider Logs { get; init; }

        public required ServiceProvider Provider { get; init; }

        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    /// <summary>Builds the real composition; the model is scripted and the Harness is the real one unless <paramref name="harness"/> is given.</summary>
    private static async Task<Rig> BuildAsync(ScriptedContractProvider llm, IAgentHarness? harness = null)
    {
        var world = await CreateWorldAsync();
        var logs = new CollectingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddDebug().AddProvider(logs));
        services.AddTestHostEnvironment("Development");
        services.AddAgentRunnerInfrastructureCore(BuildConfiguration("http://localhost:1"), "Development");
        ScriptedContractProvider.Replace(services, llm);
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Interfaces.IConnectorRegistry>(new RecordingConnectorRegistry());
        services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
        if (harness is not null)
        {
            services.AddSingleton(harness);
        }

        var provider = services.BuildServiceProvider();
        return new Rig { World = world, Executor = provider.GetServices<INodeExecutor>().OfType<AgentRouterNodeExecutor>().Single(), Llm = llm, Logs = logs, Provider = provider };
    }

    private static NodeContext Node(Guid runId, Guid tenantId, Guid agentId, Guid versionId, string item = "Please find invoice 17 attached", string? lines = null, string fallback = "other", params (string Key, string Value)[] more)
    {
        var properties = new Dictionary<string, string>
        {
            ["AgentId"] = agentId.ToString(),
            ["AgentVersionId"] = versionId.ToString(),
            ["TaskInput"] = item,
            ["Lines"] = lines ?? LinesProperty(ThreeLines, name => "edge-" + name),
            ["FallbackLine"] = fallback,
        };
        foreach (var (key, value) in more)
        {
            properties[key] = value;
        }

        return new NodeContext(runId, tenantId, "route", "agent.router", properties, NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);
    }

    private static JsonElement OutputOf(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement;

    /// <summary>A valid choice takes that line and records the reason; the model was offered a submit_result schema whose category is an enum of exactly the drawn lines, and the agent's input has the item and the lines as categories.</summary>
    [Fact]
    public async Task ValidChoice_TakesThatLine_AndTheModelIsOfferedTheDrawnLines()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("complaint", "The sender is angry."))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal("complaint", output.GetProperty("line").GetString());
        Assert.Equal("The sender is angry.", output.GetProperty("reason").GetString());
        Assert.False(output.GetProperty("fallback").GetBoolean());
        Assert.Equal(string.Empty, output.GetProperty("cause").GetString());
        Assert.Equal(1, rig.Llm.CallCount);
        Assert.Equal(1, output.GetProperty("lines").EnumerateArray().Count(l => l.GetProperty("taken").GetBoolean()));

        var request = rig.Llm.Received.Single();
        var submit = request.Tools!.Single(t => t.Name == "submit_result");
        Assert.Equal(new[] { "invoice", "complaint", "other" },
            JsonDocument.Parse(submit.InputSchemaJson).RootElement.GetProperty("properties").GetProperty("result").GetProperty("properties").GetProperty("category").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!));
        Assert.Single(request.Tools!); // no tool but submit_result
        var given = JsonDocument.Parse(request.Messages.Single(m => m.Role == "user").Content).RootElement;
        Assert.Equal("Please find invoice 17 attached", given.GetProperty("item").GetString());
        Assert.Equal(new[] { "invoice", "complaint", "other" }, given.GetProperty("categories").EnumerateArray().Select(c => c.GetProperty("id").GetString()!));
    }

    /// <summary>The previous node's output is the item when TaskInput is empty.</summary>
    [Fact]
    public async Task EmptyTaskInput_UsesThePreviousOutput()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("invoice"))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);
        var context = Node(runId, rig.World.TenantId, agentId, versionId, item: string.Empty) with { PreviousOutputPayloadJson = "{\"subject\":\"Invoice 17\"}" };

        var result = await rig.Executor.ExecuteAsync(context, default);

        Assert.Equal("invoice", OutputOf(result).GetProperty("line").GetString());
        var given = JsonDocument.Parse(rig.Llm.Received.Single().Messages.Single(m => m.Role == "user").Content).RootElement;
        Assert.Equal("Invoice 17", given.GetProperty("item").GetProperty("subject").GetString());
    }

    /// <summary>An invented line is refused, the model is given the one repair attempt, and the corrected choice is taken (two model calls, no fallback).</summary>
    [Fact]
    public async Task InventedLine_IsRepairedOnce_ThenTaken()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("refund")), Submit(Choice("invoice", "Repaired."))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        var output = OutputOf(result);
        Assert.Equal("invoice", output.GetProperty("line").GetString());
        Assert.False(output.GetProperty("fallback").GetBoolean());
        Assert.Equal(2, rig.Llm.CallCount);
    }

    /// <summary>An invented line that stays invalid after the repair takes the fallback with reason "fallback" and a plain cause; the run is not failed.</summary>
    [Fact]
    public async Task InventedLineTwice_TakesTheFallback_WithACause()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("refund")), Submit(Choice("chargeback"))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal("other", output.GetProperty("line").GetString());
        Assert.Equal("fallback", output.GetProperty("reason").GetString());
        Assert.True(output.GetProperty("fallback").GetBoolean());
        Assert.Contains("repair", output.GetProperty("cause").GetString());
        Assert.Equal("fallback", output.GetProperty("status").GetString());
        Assert.Equal(2, rig.Llm.CallCount);
        Assert.Contains("(fallback)", result.OutputSummary);
    }

    /// <summary>A needs_review answer still takes its line (a successful step) and records the status.</summary>
    [Fact]
    public async Task NeedsReview_StillTakesTheLine()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("other", "Two lines fit.", "needs_review"))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        var output = OutputOf(result);
        Assert.Equal("other", output.GetProperty("line").GetString());
        Assert.Equal("needs_review", output.GetProperty("status").GetString());
        Assert.False(output.GetProperty("fallback").GetBoolean());
    }

    /// <summary>A status failed answer means the agent could not decide: the fallback is taken.</summary>
    [Fact]
    public async Task StatusFailed_TakesTheFallback()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit("{\"status\":\"failed\",\"summary\":\"I cannot tell.\"}")));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        var output = OutputOf(result);
        Assert.True(output.GetProperty("fallback").GetBoolean());
        Assert.Equal("other", output.GetProperty("line").GetString());
    }

    /// <summary>The model failing (here, throwing) takes the fallback; the step still succeeds.</summary>
    [Fact]
    public async Task ModelError_TakesTheFallback()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider((_, _) => throw new InvalidOperationException("provider down")));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.True(output.GetProperty("fallback").GetBoolean());
        Assert.Equal("other", output.GetProperty("line").GetString());
        Assert.False(string.IsNullOrWhiteSpace(output.GetProperty("cause").GetString()));
    }

    /// <summary>With the real Harness and a tiny token allowance the step cannot finish a call, so it takes the fallback with a plain cause (budget or limit), never failing the run.</summary>
    [Fact]
    public async Task TinyTokenAllowance_RealHarness_TakesTheFallback()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("invoice"))));
        var (input, output) = TemplateSchemas();
        var (agentId, versionId) = await CreateAgentAsync(rig.World, Instructions, null, 3, 2, Array.Empty<Guid>(), inputSchemaJson: input, outputSchemaJson: output);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var decision = OutputOf(result);
        Assert.True(decision.GetProperty("fallback").GetBoolean());
        Assert.Equal("other", decision.GetProperty("line").GetString());
        var cause = decision.GetProperty("cause").GetString() ?? string.Empty;
        Assert.True(cause.Contains("budget", StringComparison.Ordinal) || cause.Contains("limit", StringComparison.Ordinal), "cause: " + cause);
    }

    /// <summary>An agent that does not fit the Classifier / Router shape (no schemas) fails Validation before any model call, never falling back.</summary>
    [Fact]
    public async Task AgentWithoutSchemas_FailsValidation_WithNoModelCall()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("invoice"))));
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "Classify.", null, 3, 8000, Array.Empty<Guid>());
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(0, rig.Llm.CallCount);
    }

    /// <summary>Lines that do not parse (no fallback) fail Validation before any model call: the server refuses this at publish, and the activity refuses it again.</summary>
    [Fact]
    public async Task MissingFallback_FailsValidation_WithNoModelCall()
    {
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(Choice("invoice"))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);
        var context = Node(runId, rig.World.TenantId, agentId, versionId);
        var withoutFallback = context with { Properties = context.Properties.Where(p => p.Key != "FallbackLine").ToDictionary(p => p.Key, p => p.Value) };

        var result = await rig.Executor.ExecuteAsync(withoutFallback, default);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal(0, rig.Llm.CallCount);
    }

    /// <summary>The reason is untrusted: control characters are removed, it is cut at the bound, and neither it nor the item reaches a log line.</summary>
    [Fact]
    public async Task Reason_IsCleanedAndBounded_AndNeverLogged()
    {
        var longReason = "SECRET-REASON-MARKER\r\n\u0007" + new string('x', 3000);
        await using var rig = await BuildAsync(new ScriptedContractProvider(Submit(JsonSerializer.Serialize(new { status = "succeeded", summary = "ok", result = new { category = "invoice", reason = longReason[..1000] } }))));
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, item: "ITEM-TEXT-MARKER"), default);

        var reason = OutputOf(result).GetProperty("reason").GetString()!;
        Assert.StartsWith("SECRET-REASON-MARKER", reason);
        Assert.DoesNotContain('\u0007', reason);
        Assert.DoesNotContain('\n', reason);
        Assert.True(reason.Length <= AgentPlatform.AgentContracts.RouterContract.MaxReasonLength);
        Assert.DoesNotContain(rig.Logs.Lines, l => l.Contains("SECRET-REASON-MARKER", StringComparison.Ordinal) || l.Contains("ITEM-TEXT-MARKER", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ part 2: stub Harness outcomes

    /// <summary>A stub Harness that answers with a fixed outcome, throws, or waits until cancelled.</summary>
    private sealed class StubHarness : IAgentHarness
    {
        private readonly Func<HarnessRequest, CancellationToken, Task<HarnessResult>> _run;

        public StubHarness(Func<HarnessRequest, CancellationToken, Task<HarnessResult>> run) => _run = run;

        public int Calls { get; private set; }

        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct)
        {
            Calls++;
            return _run(request, ct);
        }

        public static StubHarness Outcome(HarnessOutcome outcome, string? error = null) =>
            new((request, _) => Task.FromResult(new HarnessResult(outcome, null, new AgentContext(request.RunId, request.NodeId, request.TenantId), 2, ErrorMessage: error)));
    }

    /// <summary>Each Harness outcome that is not a usable choice takes the fallback and records its own plain cause; the step succeeds.</summary>
    [Theory]
    [InlineData(HarnessOutcome.LlmCallFailed, "model call failed")]
    [InlineData(HarnessOutcome.ResultInvalid, "repair")]
    [InlineData(HarnessOutcome.LlmBudgetExceeded, "budget")]
    [InlineData(HarnessOutcome.MaxIterationsExceeded, "allowed steps")]
    [InlineData(HarnessOutcome.ContextLimitExceeded, "limit")]
    [InlineData(HarnessOutcome.FinalAnswer, "did not give a choice")]
    public async Task EachUnusableOutcome_TakesTheFallback_WithItsCause(HarnessOutcome outcome, string causeFragment)
    {
        var harness = StubHarness.Outcome(outcome);
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("unused")), harness);
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.True(output.GetProperty("fallback").GetBoolean());
        Assert.Equal("other", output.GetProperty("line").GetString());
        Assert.Equal("fallback", output.GetProperty("reason").GetString());
        Assert.Contains(causeFragment, output.GetProperty("cause").GetString());
        Assert.Equal(1, harness.Calls);
    }

    /// <summary>An unhandled exception from the Harness takes the fallback.</summary>
    [Fact]
    public async Task HarnessException_TakesTheFallback()
    {
        var harness = new StubHarness((_, _) => throw new InvalidOperationException("secret prompt text boom"));
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("unused")), harness);
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId), default);

        Assert.True(OutputOf(result).GetProperty("fallback").GetBoolean());
        Assert.Contains("unexpectedly", OutputOf(result).GetProperty("cause").GetString());
        // Only the exception type is logged; its message (which could carry prompt or model text) never reaches a log.
        Assert.Contains(rig.Logs.Lines, l => l.Contains("InvalidOperationException", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Logs.Lines, l => l.Contains("secret prompt text", StringComparison.Ordinal));
    }

    /// <summary>A model that does not answer within TimeoutSeconds takes the fallback with the cause "the model timed out".</summary>
    [Fact]
    public async Task Timeout_TakesTheFallback_WithTheTimedOutCause()
    {
        var harness = new StubHarness(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
            throw new InvalidOperationException("unreachable");
        });
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("unused")), harness);
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, more: ("TimeoutSeconds", "1")), default);

        var output = OutputOf(result);
        Assert.True(output.GetProperty("fallback").GetBoolean());
        Assert.Equal("the model timed out", output.GetProperty("cause").GetString());
        Assert.Equal("other", output.GetProperty("line").GetString());
    }

    /// <summary>A cancel from the host (a run cancel or shutdown) is never turned into a fallback: it propagates.</summary>
    [Fact]
    public async Task HostCancel_Propagates_NotAFallback()
    {
        var harness = new StubHarness(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromMinutes(5), ct);
            throw new InvalidOperationException("unreachable");
        });
        await using var rig = await BuildAsync(new ScriptedContractProvider(Say("unused")), harness);
        var (agentId, versionId) = await CreateRouterAgentAsync(rig.World);
        var runId = await SeedRunAsync(rig.World.TenantId);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Executor.ExecuteAsync(Node(runId, rig.World.TenantId, agentId, versionId, more: ("TimeoutSeconds", "600")), cancel.Token));
    }
}
