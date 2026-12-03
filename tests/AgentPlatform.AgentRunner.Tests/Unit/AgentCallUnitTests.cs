// File: AgentCallUnitTests.cs
// build-agents-as-tools (queue step 17.1b-1). Unit tests of the agent-call gates and the delegate entries of the ONE binding, with no database: the REAL AgentRunBuilder builds a real PinnedToolBinding from an in-memory
// pinned agent whose delegates are Agent Cards, and the only doubles are the three ports the Runner defines (a call recorder, the audit writer and a transport adapter) so a test can see exactly what was written and whether
// the callee was reached. (The same behaviours run end to end over SQL in AgentsAsToolsRunTests.)
//   * the card matches the tool schema in the binding, and the tool name is generated from the card;
//   * a name not offered is refused as it always was (tool_not_allowed) and nothing is recorded;
//   * cycle: a callee already in the chain is refused DELEGATION_CYCLE before it runs; calling the same callee twice in a row is allowed (only the chain counts);
//   * depth: refused past min(tenant setting, 3) for settings 1, 2 and 3;
//   * the shared allowance, the callee's input schema and the kind adapter are gates too; a refusal never echoes the model's input;
//   * a callee that fails or throws becomes a tool error, a cancellation propagates, and the row is finished once with the callee's own usage;
//   * an adapter refusal (the run-time read-only check) finishes the row as refused, audits Granted then Denied and is a Refused tool error; the fail-closed audit default stops a call before any row or callee run;
//   * the shared counter is thread-safe; the tree summary is capped; call ids are deterministic; every available Kind has an adapter.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using ToolInvocationRequest = AgentPlatform.AgentHarness.Application.Models.ToolInvocationRequest;

/// <summary>Gates and delegate entries of the agent-call path; see the file header.</summary>
public sealed class AgentCallUnitTests
{
    private const string AnswerSchema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"type\":\"string\"}},\"required\":[\"answer\"]}";

    /// <summary>A recorder that remembers what was written.</summary>
    private sealed class FakeRecorder : IRunAgentCallRecorder
    {
        public List<AgentCallStart> Started { get; } = new();

        public List<(AgentCallStart Start, string Code)> Refused { get; } = new();

        public List<AgentCallFinish> Finished { get; } = new();

        public int Cleared { get; private set; }

        public Task ClearAsync(Guid runId, string nodeId, CancellationToken cancellationToken)
        {
            Cleared++;
            return Task.CompletedTask;
        }

        public Task StartAsync(AgentCallStart start, CancellationToken cancellationToken)
        {
            Started.Add(start);
            return Task.CompletedTask;
        }

        public Task FinishAsync(AgentCallFinish finish, CancellationToken cancellationToken)
        {
            Finished.Add(finish);
            return Task.CompletedTask;
        }

        public Task RecordRefusedAsync(AgentCallStart start, string refusalCode, CancellationToken cancellationToken)
        {
            Refused.Add((start, refusalCode));
            return Task.CompletedTask;
        }
    }

    /// <summary>An audit writer that remembers what was written.</summary>
    private sealed class FakeAudit : IAgentDelegationAudit
    {
        public List<AgentDelegationAuditRecord> Records { get; } = new();

        public Task RecordAsync(AgentDelegationAuditRecord record, CancellationToken cancellationToken)
        {
            Records.Add(record);
            return Task.CompletedTask;
        }
    }

    /// <summary>A Local-kind adapter that counts calls and answers as told.</summary>
    private sealed class FakeTransport : IAgentCallTransport
    {
        public int Calls { get; private set; }

        public Func<AgentCallRequest, AgentCallResult> Answer { get; set; } = _ => AgentCallResult.Completed("{\"answer\":\"ok\"}", "Fine.");

        public string Kind => AgentKinds.Reasoning;

        public Task<AgentCallResult> CallAsync(AgentCallRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            request.Usage.Add(new TokenUsage(30, 7, CostUsd: 0.0123m));
            return Task.FromResult(Answer(request));
        }
    }

    /// <summary>Everything one test needs: the built binding and the doubles around it.</summary>
    private sealed class Rig
    {
        public required FakeRecorder Recorder { get; init; }

        public required FakeAudit Audit { get; init; }

        public required FakeTransport Transport { get; init; }

        public required AgentPlatform.AgentHarness.Application.Interfaces.IToolBinding Binding { get; init; }

        public required AgentPlatform.AgentHarness.Application.Dtos.HarnessRequest Request { get; init; }

        public required DelegationStepScope Scope { get; init; }

        public required Guid RunId { get; init; }

        /// <summary>The generated tool name of a card.</summary>
        public static string NameOf(AgentCard card) => AgentCallToolNaming.For(card);
    }

    private static AgentCard Card(string name, string kind = AgentKinds.Reasoning, string inputSchema = QuerySchema) =>
        AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), name, 1, kind, "Looks things up.", inputSchema, AnswerSchema);

    private static AgentVersionDefinition Version(Guid agentId, Guid versionId, string name) =>
        new(versionId, agentId, null, name, 1, DefinitionStatus.Published, "instructions", null, 6, 8000, Guid.NewGuid(), null, DateTime.UtcNow, null, Array.Empty<Guid>(), "0000000000000000");

    /// <summary>Builds the binding of a caller at the given position, offering the given cards.</summary>
    /// <param name="cards">The callee cards the caller may call.</param>
    /// <param name="chainBefore">Agents above the caller in the chain (the step's top agent first).</param>
    /// <param name="maxDepth">The depth limit of the step.</param>
    /// <param name="allowance">The shared allowance (default: plenty).</param>
    /// <param name="scopeAudit">An audit to put in the scope instead of the recording one (for the fail-closed default).</param>
    private static async Task<Rig> BuildAsync(IReadOnlyList<AgentCard> cards, IReadOnlyList<DelegationLink>? chainBefore = null, int maxDepth = 3, StepAllowance? allowance = null, IAgentDelegationAudit? scopeAudit = null)
    {
        var recorder = new FakeRecorder();
        var audit = new FakeAudit();
        var transport = new FakeTransport();
        var callerAgent = Guid.NewGuid();
        var callerVersion = Guid.NewGuid();
        var chain = (chainBefore ?? Array.Empty<DelegationLink>()).Append(new DelegationLink(callerAgent, callerVersion)).ToArray();
        var scope = new DelegationStepScope(Guid.NewGuid(), null, Guid.NewGuid(), "agent1", maxDepth, allowance ?? new StepAllowance(20, 50), recorder, scopeAudit ?? audit);
        var position = new DelegationPosition(chain, chain.Length - 1, Guid.NewGuid(), "caller", 1);
        var agent = new PinnedAgent(Version(callerAgent, callerVersion, "caller"), Array.Empty<PinnedTool>(), new AgentToolCallLimits(8, 32), null, cards);
        var builder = new AgentRunBuilder(new RecordingConnectorRegistry(), new RecordingSessionProvider(), NullLogger.Instance, transports: new AgentCallTransportRegistry(new[] { transport }));
        var built = await builder.BuildAsync(new AgentRunSpec(scope.TenantId, scope.RunId, "agent1", agent, "{}", 6, 8, 32, scope.Allowance, null, scope, position), default);
        Assert.NotNull(built.Request);
        return new Rig { Recorder = recorder, Audit = audit, Transport = transport, Binding = built.Request!.Agent!.ToolBinding, Request = built.Request, Scope = scope, RunId = scope.RunId };
    }

    private static Task<AgentPlatform.AgentHarness.Application.Models.ToolInvocationResult> CallAsync(Rig rig, string toolName, string argumentsJson, string callId = "tc1") =>
        rig.Binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, callId, toolName, argumentsJson), default);

    private static string ErrorOf(AgentPlatform.AgentHarness.Application.Models.ToolInvocationResult result) => JsonDocument.Parse(result.ResultJson).RootElement.GetProperty("error").GetString()!;

    /// <summary>The tool the model is offered for a delegate is exactly the card's: a generated name, the card's skills as description and the callee's input schema, unedited.</summary>
    [Fact]
    public async Task TheCard_MatchesTheToolSchemaInTheBinding()
    {
        var card = Card("Invoice checker");
        var rig = await BuildAsync(new[] { card });

        var offered = rig.Request.ToolSchemas.Select(s => JsonDocument.Parse(s).RootElement).Single(e => e.GetProperty("name").GetString() == AgentCallToolNaming.For(card));
        Assert.Equal(card.Skills, offered.GetProperty("description").GetString());
        Assert.True(JsonDocument.Parse(card.InputSchemaJson).RootElement.GetRawText() == offered.GetProperty("input_schema").GetRawText());
        Assert.Equal(card.ToToolSchema().ToolName, offered.GetProperty("name").GetString());
        Assert.Contains(AgentCallToolNaming.For(card), rig.Binding.AllowedToolNames);
        Assert.StartsWith(AgentCallToolNaming.Prefix, AgentCallToolNaming.For(card), StringComparison.Ordinal);
    }

    /// <summary>A name that is not in the binding is refused as always (tool_not_allowed): the callee is not reached and nothing is recorded or audited.</summary>
    [Fact]
    public async Task ANameNotInTheBinding_IsRefused_AndNothingIsRecorded()
    {
        var rig = await BuildAsync(new[] { Card("Checker") });

        var result = await CallAsync(rig, "agent_someone_else_deadbeef", "{\"q\":\"x\"}");

        Assert.False(result.Succeeded);
        Assert.Equal(AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Equal("tool_not_allowed", ErrorOf(result));
        Assert.Equal(0, rig.Transport.Calls);
        Assert.Empty(rig.Recorder.Started);
        Assert.Empty(rig.Recorder.Refused);
        Assert.Empty(rig.Audit.Records);
    }

    /// <summary>A callee that is already in the chain is refused DELEGATION_CYCLE before it runs; the refusal is recorded as a refused row and audited Denied.</summary>
    [Fact]
    public async Task ACalleeAlreadyInTheChain_IsRefusedAsACycle_BeforeItRuns()
    {
        var top = Card("A"); // the step's top agent, which the middle agent B tries to call back
        var rig = await BuildAsync(new[] { top }, chainBefore: new[] { new DelegationLink(top.AgentId, top.AgentVersionId) });

        var result = await CallAsync(rig, Rig.NameOf(top), "{\"q\":\"x\"}");

        Assert.Equal(AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Equal("DELEGATION_CYCLE", ErrorOf(result));
        Assert.Equal(0, rig.Transport.Calls);
        var refused = Assert.Single(rig.Recorder.Refused);
        Assert.Equal("DELEGATION_CYCLE", refused.Code);
        Assert.Equal(2, refused.Start.Depth); // the caller B is at depth 1, so the refused callee would be at depth 2
        var audit = Assert.Single(rig.Audit.Records);
        Assert.Equal("DELEGATION_CYCLE", audit.RefusalCode);
        Assert.Equal(top.AgentVersionId, audit.CalleeAgentVersionId);
    }

    /// <summary>The same callee called twice, one after the other, is allowed: only the chain counts, not how often a sibling was called.</summary>
    [Fact]
    public async Task TheSameCalleeCalledTwiceInARow_IsNotACycle()
    {
        var b = Card("B");
        var rig = await BuildAsync(new[] { b });

        var first = await CallAsync(rig, Rig.NameOf(b), "{\"q\":\"1\"}", "tc1");
        var second = await CallAsync(rig, Rig.NameOf(b), "{\"q\":\"2\"}", "tc2");

        Assert.True(first.Succeeded && second.Succeeded);
        Assert.Equal(2, rig.Transport.Calls);
        Assert.Equal(2, rig.Recorder.Started.Count);
        Assert.Equal(2, rig.Recorder.Started.Select(s => s.CallId).Distinct().Count());
        Assert.Empty(rig.Recorder.Refused);
        Assert.Equal(2, rig.Audit.Records.Count);
        Assert.All(rig.Audit.Records, a => Assert.Null(a.RefusalCode));
    }

    /// <summary>The depth limit is min(tenant setting, 3): a caller at depth d may call only when d+1 does not pass it, for settings 1, 2 and 3.</summary>
    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(1, 1, true)]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, true)]
    [InlineData(3, 2, false)]
    [InlineData(3, 3, true)]
    [InlineData(99, 3, true)] // a stored value above the hard maximum is still held to 3 in code
    public async Task Depth_IsHeldToTheTenantSettingAndTheHardMaximum(int setting, int callerDepth, bool refused)
    {
        var above = Enumerable.Range(0, callerDepth).Select(_ => new DelegationLink(Guid.NewGuid(), Guid.NewGuid())).ToArray();
        var callee = Card("Deep");
        var rig = await BuildAsync(new[] { callee }, above, maxDepth: Math.Min(setting, 3));

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.Equal(refused, !result.Succeeded);
        Assert.Equal(refused ? 0 : 1, rig.Transport.Calls);
        if (refused)
        {
            Assert.Equal("DELEGATION_DEPTH", ErrorOf(result));
            Assert.Equal("DELEGATION_DEPTH", Assert.Single(rig.Audit.Records).RefusalCode);
        }
    }

    /// <summary>With no model turn or no tool call left in the shared allowance, a call is refused BUDGET_EXHAUSTED and the callee does not run.</summary>
    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 0)]
    public async Task AnExhaustedAllowance_RefusesTheCall(int turns, int toolCalls)
    {
        var callee = Card("Busy");
        var rig = await BuildAsync(new[] { callee }, allowance: new StepAllowance(turns, toolCalls));

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.Equal("BUDGET_EXHAUSTED", ErrorOf(result));
        Assert.Equal(0, rig.Transport.Calls);
        Assert.Equal("BUDGET_EXHAUSTED", Assert.Single(rig.Recorder.Refused).Code);
    }

    /// <summary>Arguments that do not satisfy the callee's input schema are refused AGENT_INPUT_MISMATCH, and the refusal never echoes the model's input.</summary>
    [Fact]
    public async Task AnInputMismatch_IsRefused_WithoutEchoingTheInput()
    {
        var callee = Card("Strict");
        var rig = await BuildAsync(new[] { callee });

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":[\"TOPSECRET-VALUE\"]}");

        Assert.Equal("AGENT_INPUT_MISMATCH", ErrorOf(result));
        Assert.DoesNotContain("TOPSECRET-VALUE", result.ResultJson, StringComparison.Ordinal);
        Assert.Equal(0, rig.Transport.Calls);
        Assert.Equal("AGENT_INPUT_MISMATCH", Assert.Single(rig.Recorder.Refused).Code);
        Assert.DoesNotContain("TOPSECRET-VALUE", JsonSerializer.Serialize(rig.Audit.Records), StringComparison.Ordinal);
    }

    /// <summary>A callee whose Kind has no adapter is refused AGENT_KIND_NOT_AVAILABLE.</summary>
    [Fact]
    public async Task AKindWithoutAnAdapter_IsRefused()
    {
        var external = Card("Outside", kind: "External");
        var rig = await BuildAsync(new[] { external });

        var result = await CallAsync(rig, Rig.NameOf(external), "{\"q\":\"x\"}");

        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", ErrorOf(result));
        Assert.Equal(0, rig.Transport.Calls);
    }

    /// <summary>A completed call returns the callee's data and summary, and its row is started and finished once with the callee's own tokens and cost.</summary>
    [Fact]
    public async Task ACompletedCall_ReturnsTheData_AndFinishesTheRowWithTheCalleesOwnUsage()
    {
        var callee = Card("Helper");
        var rig = await BuildAsync(new[] { callee });

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.True(result.Succeeded);
        using var body = JsonDocument.Parse(result.ResultJson);
        Assert.Equal("ok", body.RootElement.GetProperty("result").GetProperty("answer").GetString());
        Assert.Equal("Fine.", body.RootElement.GetProperty("untrustedSummary").GetString());
        var started = Assert.Single(rig.Recorder.Started);
        var finished = Assert.Single(rig.Recorder.Finished);
        Assert.Equal(started.CallId, finished.CallId);
        Assert.Equal(("completed", 30L, 7L, 0.0123m), (finished.State, finished.InputTokens, finished.OutputTokens, finished.CostUsd));
        Assert.Equal(1, started.Depth);
        Assert.Single(rig.Scope.Tree.ToJson()["calls"]!.AsArray());
    }

    /// <summary>A delegated call runs under an "agent.call" span carrying only the agent kind and the depth (bounded values); no run id, input, prompt or name is put on it.</summary>
    [Fact]
    public async Task TheCallSpan_CarriesTheKindAndTheDepth_AndNothingElse()
    {
        var callee = Card("Traced");
        var rig = await BuildAsync(new[] { callee });
        var spans = new List<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == AgentPlatform.Observability.Application.Telemetry.TelemetryNames.ActivitySourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Add,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"private text\"}");

        var span = Assert.Single(spans, s => s.OperationName == "agent.call");
        Assert.Equal(AgentKinds.Reasoning, span.GetTagItem(AgentPlatform.Observability.Application.Telemetry.TelemetryAttributeNames.PlatformAgentKind));
        Assert.Equal(1, span.GetTagItem(AgentPlatform.Observability.Application.Telemetry.TelemetryAttributeNames.PlatformDelegationDepth));
        Assert.DoesNotContain(span.Tags, t => (t.Value ?? string.Empty).Contains("private text", StringComparison.Ordinal) || (t.Value ?? string.Empty).Contains(rig.RunId.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A callee that fails comes back as a tool error that does not stop the caller (not a platform fault); a timed-out callee is a Timeout tool error with code TIMED_OUT.</summary>
    [Theory]
    [InlineData("RESULT_INVALID", AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.TargetRejected)]
    [InlineData("TIMED_OUT", AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.Timeout)]
    public async Task AFailedCallee_IsAToolError_NotAPlatformFault(string code, AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind kind)
    {
        var callee = Card("Flaky");
        var rig = await BuildAsync(new[] { callee });
        rig.Transport.Answer = _ => AgentCallResult.Failed(code);

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.False(result.Succeeded);
        Assert.Equal(kind, result.ErrorKind);
        Assert.Equal(code, ErrorOf(result));
        var finished = Assert.Single(rig.Recorder.Finished);
        Assert.Equal(("failed", code), (finished.State, finished.RefusalCode));
    }

    /// <summary>An exception in the adapter becomes a failed call (CALL_ERROR); a cancellation is never turned into a result: it propagates after the row is finished as failed.</summary>
    [Fact]
    public async Task AnAdapterException_IsAFailedCall_AndACancelPropagates()
    {
        var callee = Card("Broken");
        var rig = await BuildAsync(new[] { callee });
        rig.Transport.Answer = _ => throw new InvalidOperationException("boom");
        var failed = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}", "tc1");
        Assert.Equal("CALL_ERROR", ErrorOf(failed));

        rig.Transport.Answer = _ => throw new OperationCanceledException();
        await Assert.ThrowsAsync<OperationCanceledException>(() => CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}", "tc2"));
        Assert.Equal("CANCELLED", rig.Recorder.Finished.Last().RefusalCode);
    }

    /// <summary>The shared counter never goes below zero and never hands the same unit to two callers, even under heavy contention.</summary>
    [Fact]
    public async Task TheSharedAllowance_IsThreadSafe()
    {
        var allowance = new StepAllowance(1000, 700);
        var turns = 0;
        var calls = 0;
        await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                if (allowance.TryConsumeTurn())
                {
                    Interlocked.Increment(ref turns);
                }

                if (allowance.TryConsumeToolCall())
                {
                    Interlocked.Increment(ref calls);
                }
            }
        })));

        Assert.Equal(1000, turns);
        Assert.Equal(700, calls);
        Assert.Equal(0, allowance.RemainingTurns);
        Assert.Equal(0, allowance.RemainingToolCalls);
        Assert.False(allowance.TryConsumeTurn());
        Assert.Equal(0, new StepAllowance(-5, -5).RemainingTurns);
    }

    /// <summary>The usage tally adds tokens and cost from many threads without loss.</summary>
    [Fact]
    public async Task TheUsageTally_AddsWithoutLoss()
    {
        var tally = new HarnessUsageTally();
        await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                tally.Add(new TokenUsage(20, 10, CostUsd: 0.0001m));
            }
        })));

        Assert.Equal(32000, tally.InputTokens);
        Assert.Equal(16000, tally.OutputTokens);
        Assert.Equal(0.16m, tally.CostUsd);
    }

    /// <summary>The tree summary keeps at most 50 calls and says it cut the rest; names are cut and no free text is possible (only the typed members).</summary>
    [Fact]
    public void TheTreeSummary_IsCapped()
    {
        var tree = new DelegationTree();
        for (var i = 0; i < 60; i++)
        {
            tree.Add(Guid.NewGuid(), Guid.NewGuid(), new string('n', 300), 1, "Reasoning", 1, "completed", null, 1, 1, 0m, 5);
        }

        var json = tree.ToJson();
        Assert.Equal(DelegationTree.MaxNodes, json["calls"]!.AsArray().Count);
        Assert.True(json["truncated"]!.GetValue<bool>());
        Assert.Equal(DelegationTree.MaxNameLength, json["calls"]![0]!["agentName"]!.GetValue<string>().Length);
    }

    /// <summary>Call ids are derived from the run, node and call path: the same call of a re-run attempt gets the same id, a different call a different one.</summary>
    [Fact]
    public void CallIds_AreDeterministic()
    {
        var run = Guid.NewGuid();
        var parent = AgentCallIds.Root(run, "n1");
        Assert.Equal(parent, AgentCallIds.Root(run, "n1"));
        Assert.NotEqual(parent, AgentCallIds.Root(run, "n2"));
        Assert.Equal(AgentCallIds.Child(run, "n1", parent, "tc1"), AgentCallIds.Child(run, "n1", parent, "tc1"));
        Assert.NotEqual(AgentCallIds.Child(run, "n1", parent, "tc1"), AgentCallIds.Child(run, "n1", parent, "tc2"));
    }

    /// <summary>Every Available kind row has an adapter (and a runtime); a row that is Available without one is reported; an unavailable row needs none.</summary>
    [Fact]
    public void EveryAvailableKind_NeedsAnAdapter()
    {
        var registry = new AgentCallTransportRegistry(new[] { new FakeTransport() });
        var rows = new[]
        {
            new AgentKindInfo("Reasoning", "Reasoning agent", "x", true, 10),
            new AgentKindInfo("Deterministic", "Rule agent", "x", false, 20),
        };
        Assert.Empty(registry.AvailableWithoutAdapter(rows));
        Assert.Empty(AgentKindAdapterStartupCheck.Missing(rows, registry));

        var withExternal = rows.Append(new AgentKindInfo("External", "Outside agent", "x", true, 30)).ToArray();
        Assert.Equal(new[] { "External" }, AgentKindAdapterStartupCheck.Missing(withExternal, registry));
        Assert.Throws<InvalidOperationException>(() => new AgentCallTransportRegistry(new IAgentCallTransport[] { new FakeTransport(), new FakeTransport() }));
    }

    /// <summary>An adapter that refuses after admission (DELEGATE_NOT_READ_ONLY): the row is finished as refused, the audit holds Granted then Denied, the tree node is refused, and the caller gets a Refused tool error.</summary>
    [Fact]
    public async Task AnAdapterRefusal_FinishesTheRowRefused_AuditsDenied_AndIsARefusedToolError()
    {
        var callee = Card("Writer");
        var rig = await BuildAsync(new[] { callee });
        rig.Transport.Answer = _ => AgentCallResult.Refused("DELEGATE_NOT_READ_ONLY");

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.False(result.Succeeded);
        Assert.Equal(AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Equal("DELEGATE_NOT_READ_ONLY", ErrorOf(result));
        Assert.Equal(("refused", "DELEGATE_NOT_READ_ONLY"), (Assert.Single(rig.Recorder.Finished).State, rig.Recorder.Finished[0].RefusalCode));
        Assert.Equal(new string?[] { null, "DELEGATE_NOT_READ_ONLY" }, rig.Audit.Records.Select(r => r.RefusalCode).ToArray());
    }

    /// <summary>An adapter that cannot verify the callee (DELEGATE_UNVERIFIED): the row is finished refused with that code, the audit reason (Denied, after Granted) is the same code, the tree node carries it, and the caller gets a Refused tool error.</summary>
    [Fact]
    public async Task AnUnverifiedRefusal_IsRecordedAuditedAndTreedWithTheSameCode()
    {
        var callee = Card("Unknown");
        var rig = await BuildAsync(new[] { callee });
        rig.Transport.Answer = _ => AgentCallResult.Refused("DELEGATE_UNVERIFIED");

        var result = await CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}");

        Assert.False(result.Succeeded);
        Assert.Equal(AgentPlatform.AgentHarness.Application.Models.ToolInvocationErrorKind.Refused, result.ErrorKind);
        Assert.Equal("DELEGATE_UNVERIFIED", ErrorOf(result));
        Assert.Equal(("refused", "DELEGATE_UNVERIFIED"), (Assert.Single(rig.Recorder.Finished).State, rig.Recorder.Finished[0].RefusalCode));
        Assert.Equal(new string?[] { null, "DELEGATE_UNVERIFIED" }, rig.Audit.Records.Select(r => r.RefusalCode).ToArray());
        Assert.Contains("could not be checked", DelegatedCallRunner.MessageFor("DELEGATE_UNVERIFIED", 3), StringComparison.Ordinal);
    }

    /// <summary>A host with the fail-closed default audit cannot delegate: the grant throws before any row is stored and before the callee is reached.</summary>
    [Fact]
    public async Task WithNoPlatformAudit_ACallStopsBeforeAnyRowOrCalleeRun()
    {
        var callee = Card("Helper");
        var rig = await BuildAsync(new[] { callee }, scopeAudit: new AgentPlatform.AgentRunner.Infrastructure.ExternalServices.UnavailableAgentDelegationAudit());

        await Assert.ThrowsAsync<InvalidOperationException>(() => CallAsync(rig, Rig.NameOf(callee), "{\"q\":\"x\"}"));

        Assert.Equal(0, rig.Transport.Calls);
        Assert.Empty(rig.Recorder.Started);
    }
}
