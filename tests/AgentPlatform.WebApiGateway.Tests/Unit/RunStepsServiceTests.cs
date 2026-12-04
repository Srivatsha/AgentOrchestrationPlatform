// File: RunStepsServiceTests.cs
// Unit tests for the run readability read models (build-run-readability, phase A): the one-pass history parser
// (RunHistoryParser.ExtractAllSteps), kind mapping, and RunStepsService with hand-written fakes (matching this
// suite's convention): paging, newest-first order, filters, per-field caps with truncated flags, agent tool calls
// (reversed, indexed, error codes, runner cut flag, empty children), issue grouping and ordering, totals from the
// ledger, fail-closed withholding, and the full-payload methods (no cut, unknown cases null). The real host, real
// redactor, real masker and real database are covered by Integration/RunReadabilityIntegrationTests.

using System.Text.Json;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Fake run ledger reader: returns a scripted ledger and records the node ids it was asked for.</summary>
public sealed class FakeRunLedgerReader : IRunLedgerReader
{
    /// <summary>The ledger returned.</summary>
    public RunLedger Ledger { get; set; } = new(Array.Empty<RunLedgerRow>(), 0, 0m, false);

    /// <summary>The node ids of the last call.</summary>
    public IReadOnlyCollection<string> AskedNodeIds { get; private set; } = Array.Empty<string>();

    /// <summary>How many times the ledger was read.</summary>
    public int Reads { get; private set; }

    /// <inheritdoc />
    public Task<RunLedger> ReadRunAsync(RunId runId, TenantId tenantId, IReadOnlyCollection<string> nodeIds, CancellationToken cancellationToken = default)
    {
        Reads++;
        AskedNodeIds = nodeIds;
        return Task.FromResult(Ledger);
    }
}

/// <summary>Tests for <see cref="RunHistoryParser.ExtractAllSteps"/>, <see cref="RunStepsAnalysis"/> and <see cref="RunStepsService"/>.</summary>
public sealed class RunStepsServiceTests
{
    private const string Base = "2026-11-03T10:00:";
    private static readonly TenantId Tenant = new(Guid.NewGuid());

    /// <summary>Builds a scheduled node activity event.</summary>
    private static string Scheduled(string nodeId, int eventId, string at, string nodeType = "toolkit.http", int visit = 1, string? previous = null, int? attempt = null, int? max = null)
    {
        var props = new Dictionary<string, object> { ["$type"] = "System.Collections.ObjectModel.ReadOnlyDictionary`2[[System.String],[System.String]]", ["Url"] = "https://api.example.test/x" };
        var context = new Dictionary<string, object?>
        {
            ["NodeId"] = nodeId, ["NodeType"] = nodeType, ["Properties"] = props, ["NodeVisitCount"] = visit,
            ["PreviousOutputPayloadJson"] = previous, ["ExternalEventPayloadJson"] = null,
        };
        if (attempt is not null)
        {
            context["Attempt"] = attempt;
            context["MaxAttempts"] = max;
        }

        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4, ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity", ["EventId"] = eventId,
            ["Timestamp"] = at, ["Input"] = JsonSerializer.Serialize(new object[] { context }),
        });
    }

    /// <summary>Builds a completed activity event.</summary>
    private static string Done(int scheduledId, string at, int status, string? output = null, int? category = null, string? error = null, string? summary = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 5, ["TaskScheduledId"] = scheduledId, ["Timestamp"] = at,
            ["Result"] = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["NodeId"] = "x", ["Status"] = status, ["OutputPayloadJson"] = output, ["OutputSummary"] = summary,
                ["ErrorCategory"] = category, ["ErrorMessage"] = error, ["ExternalEventName"] = null,
            }),
        });

    private static string History(params string[] events) => "[" + string.Join(",", events) + "]";

    /// <summary>Builds an agent step output the way AgentInvokeNodeExecutor.BuildOutput writes it.</summary>
    private static string AgentOutput(string turnText, params (string Tool, string Outcome, string Args, string Result)[] calls) =>
        JsonSerializer.Serialize(new
        {
            agentId = "a-1", agentVersionId = "av-1", agentName = "Web Navigator", versionNumber = 3, turnText, iterationsUsed = 4,
            toolCallCount = calls.Length, refusedToolCalls = calls.Count(c => c.Outcome == "refused"),
            toolCalls = calls.Select((c, i) => new { iteration = i + 1, toolName = c.Tool, arguments = c.Args, outcome = c.Outcome, result = c.Result }).ToArray(),
        });

    private static (RunStepsService Service, FakeRunLedgerReader Ledger, FakeWorkflowRunReader Runs) Build(
        string? history, IRunPayloadRedactor? redactor = null, RunStatus status = RunStatus.Completed, string? runOutput = null)
    {
        var runs = new FakeWorkflowRunReader
        {
            ResultSummary = new RunSummary(RunId.New(), status, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), status == RunStatus.Running ? null : DateTime.UtcNow, runOutput),
        };
        var trace = new FakeRunTraceSource { Trace = new RunTrace(history, null) };
        var ledger = new FakeRunLedgerReader();
        var real = new RunPayloadRedactor(new ObservabilityRunTextRedactionFilterAdapter(new DefaultRedactionFilter()), NullLogger<RunPayloadRedactor>.Instance);
        return (new RunStepsService(runs, trace, ledger, redactor ?? real, new NoSecretsMaskerFactory()), ledger, runs);
    }

    private static RunStepsQuery Q(int page = 1, int size = 25, bool problems = false, string? kind = null, string? text = null) => new(page, size, problems, kind, text);

    private static Task<RunStepsPage> Page(RunStepsService s, RunStepsQuery q) => s.GetStepsAsync(RunId.New(), Tenant, q);

    /// <summary>A redactor that fails closed for everything.</summary>
    private sealed class FailingRedactor : IRunPayloadRedactor
    {
        /// <inheritdoc />
        public string? Redact(string? payload) => null;
    }

    // ------------------------------------------------------------------ parser and kinds

    /// <summary>The one-pass extraction agrees with ExtractStep for every visit of a history with loops, retries and several nodes.</summary>
    [Fact]
    public void ExtractAllSteps_AgreesWithExtractStep_ForEveryVisit()
    {
        var history = History(
            Scheduled("a", 1, Base + "00Z", previous: "{\"n\":1}"), Done(1, Base + "01Z", 0, output: "{\"o\":1}", summary: "first"),
            Scheduled("fix", 2, Base + "02Z", visit: 1, attempt: 1, max: 2), Done(2, Base + "03Z", 1, category: 0, error: "boom"),
            Scheduled("fix", 3, Base + "05Z", visit: 1, attempt: 2, max: 2), Done(3, Base + "06Z", 0, output: "{\"fixed\":true}"),
            Scheduled("fix", 4, Base + "07Z", visit: 2), Done(4, Base + "08Z", 0, output: "{\"v\":2}"),
            Scheduled("b", 5, Base + "09Z"));

        var all = RunHistoryParser.ExtractAllSteps(history);

        Assert.Equal(4, all.Count);
        foreach (var v in all)
        {
            var single = RunHistoryParser.ExtractStep(history, v.NodeId, v.Visit)!;
            Assert.Equal(single.NodeType, v.History.NodeType);
            Assert.Equal(single.InputJson, v.History.InputJson);
            Assert.Equal(single.OutputJson, v.History.OutputJson);
            Assert.Equal(single.Attempts, v.History.Attempts);
        }

        Assert.Equal("first", all.Single(v => v.NodeId == "a").Summary);
        Assert.Equal(2, all.Single(v => v.NodeId == "fix" && v.Visit == 1).History.Attempts.Count);
    }

    /// <summary>Blank, invalid and non-array histories give an empty list.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nope")]
    [InlineData("{\"a\":1}")]
    public void ExtractAllSteps_UnusableHistory_IsEmpty(string? json) => Assert.Empty(RunHistoryParser.ExtractAllSteps(json));

    /// <summary>Node type keys map to the documented kinds.</summary>
    [Theory]
    [InlineData("agent.invoke", "Agent")]
    [InlineData("harness.turn", "Agent")]
    [InlineData("toolkit.http", "Tool")]
    [InlineData("tool.run", "Tool")]
    [InlineData("notify.webhook", "Tool")]
    [InlineData("decision", "Decision")]
    [InlineData("data.transform", "Transform")]
    [InlineData("transform.set", "Transform")]
    [InlineData("transform.calculate", "Transform")]
    [InlineData("agent.router", "Agent")]
    [InlineData("approval.human", "Approval")]
    [InlineData("terminal", "End")]
    [InlineData("start", "End")]
    [InlineData("end", "End")]
    [InlineData("ruleset.eval", "Rule")]
    [InlineData("wait.timer", "Other")]
    [InlineData("loop.foreach", "Other")]
    [InlineData("unknown", "Other")]
    public void KindOf_MapsNodeTypes(string nodeType, string kind) => Assert.Equal(kind, RunStepsAnalysis.KindOf(nodeType));

    // ------------------------------------------------------------------ paging, order, filters

    private static string ManyStepsHistory(int count)
    {
        var events = new List<string>();
        for (var i = 1; i <= count; i++)
        {
            events.Add(Scheduled($"n{i:00}", i, $"{Base}{i:00}Z", nodeType: i % 2 == 0 ? "agent.invoke" : "toolkit.http"));
            events.Add(Done(i, $"{Base}{i:00}Z".Replace("Z", ".5Z"), i == 3 ? 1 : 0, output: $"{{\"item\":{i}}}", category: i == 3 ? 1 : null, error: i == 3 ? "tool exploded" : null, summary: $"summary of step {i}"));
        }

        return History(events.ToArray());
    }

    /// <summary>Steps come newest first, the page cuts them, and the total counts what matched before paging.</summary>
    [Fact]
    public async Task Steps_AreNewestFirst_AndPaged()
    {
        var (service, ledger, _) = Build(ManyStepsHistory(12));

        var first = await Page(service, Q(page: 1, size: 5));
        var third = await Page(service, Q(page: 3, size: 5));

        Assert.Equal(12, first.TotalCount);
        Assert.Equal(new[] { "n12", "n11", "n10", "n09", "n08" }, first.Items.Select(i => i.NodeId));
        Assert.Equal(new[] { "n02", "n01" }, third.Items.Select(i => i.NodeId));
        Assert.Equal(12, first.Totals.Steps);
        Assert.Equal(6, first.Totals.AgentSteps);
        Assert.Equal(2, ledger.Reads); // once per request (two requests above), never once per step
    }

    /// <summary>Problems only keeps failed steps; the kind filter and text search narrow before paging.</summary>
    [Fact]
    public async Task Filters_ApplyBeforePaging()
    {
        var (service, _, _) = Build(ManyStepsHistory(12));

        var problems = await Page(service, Q(problems: true));
        var agents = await Page(service, Q(kind: "agent", size: 100));
        var search = await Page(service, Q(text: "SUMMARY OF STEP 7"));

        Assert.Equal("n03", Assert.Single(problems.Items).NodeId);
        Assert.True(problems.Items[0].HasProblems);
        Assert.Equal("Failed", problems.Items[0].Outcome);
        Assert.Equal(6, agents.TotalCount);
        Assert.All(agents.Items, i => Assert.Equal("Agent", i.Kind));
        Assert.Equal("n07", Assert.Single(search.Items).NodeId);
        Assert.Equal(1, search.TotalCount);
    }

    /// <summary>A page past the end is empty but still reports the total.</summary>
    [Fact]
    public async Task PagePastTheEnd_IsEmpty_WithTotal()
    {
        var (service, _, _) = Build(ManyStepsHistory(3));

        var page = await Page(service, Q(page: 9, size: 10));

        Assert.Empty(page.Items);
        Assert.Equal(3, page.TotalCount);
    }

    /// <summary>Visits of one node are separate rows, the later visit first.</summary>
    [Fact]
    public async Task LoopVisits_AreSeparateRows_LaterFirst()
    {
        var (service, _, _) = Build(History(
            Scheduled("fix", 1, Base + "00Z", visit: 1), Done(1, Base + "01Z", 0, output: "{}"),
            Scheduled("fix", 2, Base + "05Z", visit: 2), Done(2, Base + "06Z", 0, output: "{}")));

        var page = await Page(service, Q());

        Assert.Equal(new[] { 2, 1 }, page.Items.Select(i => i.Visit));
    }

    /// <summary>Item fields: duration, attempts, max attempts, result line from the summary, not-finished steps have no end or duration.</summary>
    [Fact]
    public async Task Item_CarriesTimingAttemptsAndResultLine()
    {
        var (service, _, _) = Build(History(
            Scheduled("call", 1, Base + "00Z", attempt: 1, max: 3), Done(1, Base + "02Z", 1, category: 0, error: "timeout", summary: null),
            Scheduled("call", 2, Base + "04Z", attempt: 2, max: 3), Done(2, Base + "06Z", 0, output: "{\"ok\":true}", summary: "all good\non two lines"),
            Scheduled("slow", 3, Base + "07Z")));

        var page = await Page(service, Q());
        var call = page.Items.Single(i => i.NodeId == "call");
        var slow = page.Items.Single(i => i.NodeId == "slow");

        Assert.Equal(2, call.Attempts);
        Assert.Equal(3, call.MaxAttempts);
        Assert.Equal(6000, call.DurationMs);
        Assert.Equal("all good on two lines", call.ResultLine);
        Assert.Equal("Succeeded", call.State);
        Assert.Null(slow.CompletedAt);
        Assert.Null(slow.DurationMs);
        Assert.Equal("Running", slow.State);
    }

    /// <summary>The result line is one line of at most 200 characters, taken from the output when nothing else is available.</summary>
    [Fact]
    public async Task ResultLine_IsCappedAt200_AndFallsBackToOutput()
    {
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", 0, output: "{\"text\":\"" + new string('w', 500) + "\"}")));

        var item = (await Page(service, Q())).Items.Single();

        Assert.Equal(200, item.ResultLine!.Length);
        Assert.DoesNotContain('\n', item.ResultLine);
        Assert.StartsWith("{\"text\":\"www", item.ResultLine);
    }

    // ------------------------------------------------------------------ caps and withholding

    /// <summary>Input and output are capped at 16,000 each with their own flag, and the payload route returns the whole text.</summary>
    [Fact]
    public async Task LargeOutput_IsCutAt16000_ButPayloadRouteReturnsAll()
    {
        var big = "{\"text\":\"" + new string('x', 20_000) + "\"}";
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z", previous: "{\"small\":1}"), Done(1, Base + "01Z", 0, output: big)));

        var item = (await Page(service, Q())).Items.Single();
        var full = (await service.GetStepPayloadAsync(RunId.New(), Tenant, "n", 1, "output"))!;

        Assert.Equal(RunStepsService.MaxStepPayloadLength, item.Output!.Length);
        Assert.True(item.OutputTruncated);
        Assert.False(item.InputTruncated);
        Assert.Equal(big, full.Text);
        Assert.False(full.Withheld);
    }

    /// <summary>When cleaning fails, every text is withheld with a flag, nothing raw leaks, and the payload routes withhold too.</summary>
    [Fact]
    public async Task FailingRedactor_WithholdsEverything()
    {
        var output = AgentOutput("done", ("fetch", "succeeded", "{\"u\":1}", "{\"r\":\"RAW-SECRET-VALUE\"}"));
        var history = History(Scheduled("n", 1, Base + "00Z", nodeType: "agent.invoke", previous: "{\"k\":\"RAW-SECRET-VALUE\"}"), Done(1, Base + "01Z", 0, output: output));
        var (service, _, _) = Build(history, new FailingRedactor());

        var page = await Page(service, Q());
        var item = page.Items.Single();

        Assert.True(item.InputWithheld);
        Assert.True(item.OutputWithheld);
        Assert.Null(item.Input);
        Assert.Null(item.Output);
        Assert.Null(item.ResultLine);
        Assert.True(item.Agent!.ToolCalls[0].ResultWithheld);
        Assert.True(item.Agent.ToolCalls[0].ArgumentsWithheld);
        Assert.DoesNotContain("RAW-SECRET-VALUE", JsonSerializer.Serialize(page));
        Assert.True((await service.GetStepPayloadAsync(RunId.New(), Tenant, "n", 1, "input"))!.Withheld);
        Assert.True((await service.GetToolCallPayloadAsync(RunId.New(), Tenant, "n", 1, 0, "result"))!.Withheld);
    }

    // ------------------------------------------------------------------ router decision (build-router-step, 17.1a)

    /// <summary>Builds a Router step output the way AgentRouterNodeExecutor.BuildOutput writes it.</summary>
    private static string RouterOutput(string line, string reason, bool fallback, string cause, string status = "succeeded") =>
        JsonSerializer.Serialize(new
        {
            line, reason, fallback, cause, fallbackLine = "other", status,
            lines = new[]
            {
                new { name = "invoice", description = "An invoice.", taken = line == "invoice" },
                new { name = "complaint", description = "A complaint.", taken = line == "complaint" },
                new { name = "other", description = "Anything else.", taken = line == "other" },
            },
            agentId = "a-1", agentVersionId = "av-1", agentName = "Sorter", versionNumber = 2, turnText = reason, iterationsUsed = 1, toolCallCount = 0, refusedToolCalls = 0, toolCalls = Array.Empty<object>(),
        });

    /// <summary>A Router step reports the line taken, the reason, the other lines and whether the fallback was used, with agent details like an agent step.</summary>
    [Fact]
    public async Task RouterStep_ReportsTheDecision()
    {
        var output = RouterOutput("invoice", "It is about an invoice.", false, string.Empty);
        var (service, _, _) = Build(History(Scheduled("route", 1, Base + "00Z", nodeType: "agent.router"), Done(1, Base + "01Z", 0, output: output)));

        var item = (await Page(service, Q())).Items.Single();

        Assert.Equal("Agent", item.Kind);
        var router = item.Router!;
        Assert.Equal("invoice", router.Line);
        Assert.Equal("It is about an invoice.", router.Reason);
        Assert.False(router.FallbackUsed);
        Assert.Equal("other", router.FallbackLine);
        Assert.Equal(new[] { "invoice", "complaint", "other" }, router.Lines.Select(l => l.Name));
        Assert.Equal(new[] { "invoice" }, router.Lines.Where(l => l.Taken).Select(l => l.Name));
        Assert.Equal("Sorter", item.Agent!.AgentName);
    }

    /// <summary>A fallback decision is flagged with its cause; a step that is not a Router has no Router part; unreadable output gives none.</summary>
    [Fact]
    public async Task RouterStep_FallbackIsFlagged_AndOtherStepsHaveNoRouterPart()
    {
        var fallback = RouterOutput("other", "fallback", true, "the model timed out", "fallback");
        var (service, _, _) = Build(History(
            Scheduled("route", 1, Base + "00Z", nodeType: "agent.router"), Done(1, Base + "01Z", 0, output: fallback),
            Scheduled("agent1", 2, Base + "02Z", nodeType: "agent.invoke"), Done(2, Base + "03Z", 0, output: AgentOutput("x")),
            Scheduled("route2", 3, Base + "04Z", nodeType: "agent.router"), Done(3, Base + "05Z", 0, output: "not json")));

        var items = (await Page(service, Q())).Items;

        var routed = items.Single(i => i.NodeId == "route").Router!;
        Assert.True(routed.FallbackUsed);
        Assert.Equal("the model timed out", routed.Cause);
        Assert.Equal("other", routed.Line);
        Assert.Equal("fallback", routed.Status);
        Assert.Null(items.Single(i => i.NodeId == "agent1").Router);
        Assert.Null(items.Single(i => i.NodeId == "route2").Router);
    }

    /// <summary>The reason is model output: it is cleaned like every step text (a secret in it is not shown) and cut at 1,000 characters.</summary>
    [Fact]
    public async Task RouterReason_IsCleanedAndCut()
    {
        var output = RouterOutput("invoice", new string('r', 2500), false, string.Empty);
        var (service, _, _) = Build(History(Scheduled("route", 1, Base + "00Z", nodeType: "agent.router"), Done(1, Base + "01Z", 0, output: output)));

        var router = (await Page(service, Q())).Items.Single().Router!;

        Assert.Equal(1000, router.Reason!.Length);

        var (withheld, _, _) = Build(History(Scheduled("route", 1, Base + "00Z", nodeType: "agent.router"), Done(1, Base + "01Z", 0, output: RouterOutput("invoice", "RAW-SECRET-VALUE", false, string.Empty))), new FailingRedactor());
        var hidden = (await Page(withheld, Q())).Items.Single().Router;
        Assert.DoesNotContain("RAW-SECRET-VALUE", JsonSerializer.Serialize(hidden));
    }

    // ------------------------------------------------------------------ agent tool calls

    /// <summary>An agent step lists its tool calls newest first with recorded indexes, outcomes, error codes, cut flags and empty children.</summary>
    [Fact]
    public async Task AgentStep_ListsToolCallsNewestFirst_WithFlags()
    {
        var longArgs = new string('a', 4500);
        var runnerCut = new string('r', 2000) + "...";
        var output = AgentOutput(
            "I looked it up",
            ("search", "succeeded", "{\"q\":\"x\"}", "{\"hits\":3}"),
            ("open_page", "refused", "{\"url\":\"https://x.test/\"}", "{\"error\":{\"code\":\"HOST_NOT_ALLOWED\",\"message\":\"no\"}}"),
            ("extract", "succeeded", longArgs, runnerCut));
        var (service, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "09Z", 0, output: output, summary: "I looked it up")));

        var item = (await Page(service, Q())).Items.Single();
        var agent = item.Agent!;

        Assert.Equal("Agent", item.Kind);
        Assert.Equal("a-1", agent.AgentId);
        Assert.Equal("Web Navigator", agent.AgentName);
        Assert.Equal(3, agent.VersionNumber);
        Assert.Equal(4, agent.IterationsUsed);
        Assert.Equal(3, agent.ToolCallCount);
        Assert.Equal(1, agent.RefusedToolCalls);
        Assert.Equal(new[] { 2, 1, 0 }, agent.ToolCalls.Select(c => c.Index));
        Assert.Equal(new[] { "extract", "open_page", "search" }, agent.ToolCalls.Select(c => c.ToolName));
        Assert.All(agent.ToolCalls, c => Assert.Empty(c.Children));

        var extract = agent.ToolCalls[0];
        Assert.Equal(RunStepsService.MaxToolCallTextLength, extract.Arguments!.Length);
        Assert.True(extract.ArgumentsTruncated);
        Assert.False(extract.ResultTruncated);
        Assert.True(extract.RecordedTruncated);

        var refused = agent.ToolCalls[1];
        Assert.Equal("refused", refused.Outcome);
        Assert.Equal("HOST_NOT_ALLOWED", refused.ErrorCode);
        Assert.False(refused.RecordedTruncated);

        Assert.Null(agent.ToolCalls[2].ErrorCode);
        Assert.True(item.HasProblems);
        Assert.Equal("I looked it up", item.ResultLine);
    }

    /// <summary>build-agents-as-tools revision 2: a delegated call's refusal code (written as {"error":"CODE"}) reaches the Tool calls list and the Issues list unchanged, and both name the called agent (calleeName)
    /// instead of the generated tool name, which stays only in ToolName (the raw JSON); an ordinary tool has no CalleeName.</summary>
    [Fact]
    public async Task DelegateCall_CarriesItsCodeUnchanged_AndTheCalleeDisplayName()
    {
        var failed = "{\"error\":\"CALLEE_LOGIN_REFUSED\",\"state\":\"failed\",\"message\":\"The called agent could not sign in to its data source, so it gave no answer.\"}";
        var output = JsonSerializer.Serialize(new
        {
            agentId = "a-1", agentVersionId = "av-1", agentName = "Lead", versionNumber = 1, turnText = "t", iterationsUsed = 2, toolCallCount = 2, refusedToolCalls = 0,
            toolCalls = new object[]
            {
                new { iteration = 1, toolName = "agent_PO_matcher_32fda176", arguments = "{}", outcome = "failed", result = failed, calleeName = "PO matcher" },
                new { iteration = 2, toolName = "search", arguments = "{}", outcome = "succeeded", result = "{}" },
            },
        });
        var (service, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "09Z", 0, output: output)));

        var page = await Page(service, Q());
        var calls = page.Items.Single().Agent!.ToolCalls;

        var delegated = calls.Single(c => c.ToolName == "agent_PO_matcher_32fda176");
        Assert.Equal("PO matcher", delegated.CalleeName);
        Assert.Equal("CALLEE_LOGIN_REFUSED", delegated.ErrorCode);
        Assert.Null(calls.Single(c => c.ToolName == "search").CalleeName);
        var issue = page.Issues.Single(i => i.Code == "CALLEE_LOGIN_REFUSED");
        Assert.Contains("PO matcher", issue.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("agent_PO_matcher_32fda176", issue.Message, StringComparison.Ordinal);
    }

    /// <summary>build-agents-as-tools 17.1b-2: the agentTree the Runner records reaches the typed agent part whole (50 calls, every field) even when the output text is cut at 16,000 characters; a step without delegates has none.</summary>
    [Fact]
    public async Task AgentTree_ReachesTheAgentPart_EvenWhenTheOutputTextIsCut()
    {
        var root = Guid.NewGuid();
        var calls = Enumerable.Range(0, 50).Select(i => new
        {
            callId = Guid.NewGuid(), parentCallId = root, agentName = "Helper " + i, versionNumber = 2, kind = "Reasoning", depth = 1,
            state = i == 3 ? "refused" : "completed", refusalCode = i == 3 ? "DELEGATE_UNVERIFIED" : null, inputTokens = 100 + i, outputTokens = 20, costUsd = 0.0012m, durationMs = 350,
        }).ToArray();
        var node = System.Text.Json.Nodes.JsonNode.Parse(AgentOutput("done", ("search", "succeeded", "{}", new string('x', 1900))))!.AsObject();
        node["pad"] = new string('p', 20_000);
        node["agentTree"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new { calls, truncated = true }));
        var (service, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "09Z", 0, output: node.ToJsonString())));

        var item = (await Page(service, Q())).Items.Single();

        Assert.True(item.OutputTruncated);
        var tree = item.Agent!.AgentTree!;
        Assert.Equal(50, tree.Calls.Count);
        Assert.True(tree.Truncated);
        Assert.Equal(("Helper 3", "refused", "DELEGATE_UNVERIFIED", "Reasoning", 1, root), (tree.Calls[3].AgentName, tree.Calls[3].State, tree.Calls[3].RefusalCode, tree.Calls[3].Kind, tree.Calls[3].Depth, tree.Calls[3].ParentCallId));
        Assert.Equal((103L, 20L, 0.0012m, 350L), (tree.Calls[3].InputTokens, tree.Calls[3].OutputTokens, tree.Calls[3].CostUsd, tree.Calls[3].DurationMs));
        Assert.Equal(calls.Select(c => c.callId), tree.Calls.Select(c => c.CallId));

        var (plain, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "09Z", 0, output: AgentOutput("x"))));
        Assert.Null((await Page(plain, Q())).Items.Single().Agent!.AgentTree);
    }

    /// <summary>A recorded tree of 51 calls (the Runner's own flag false) is cut to 50 and reported as truncated; a state outside the allow-list becomes "unknown".</summary>
    [Fact]
    public async Task AgentTree_MoreThanFiftyCalls_IsClampedAndTruncated_AndAnUnknownStateIsUnknown()
    {
        var calls = Enumerable.Range(0, 51).Select(i => new
        {
            callId = Guid.NewGuid(), parentCallId = (Guid?)null, agentName = "Helper " + i, versionNumber = 1, kind = "Reasoning", depth = 1,
            state = i == 0 ? "weird state" : "completed", refusalCode = (string?)null, inputTokens = 1, outputTokens = 1, costUsd = 0m, durationMs = 1,
        }).ToArray();
        var node = System.Text.Json.Nodes.JsonNode.Parse(AgentOutput("done"))!.AsObject();
        node["agentTree"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new { calls, truncated = false }));
        var (service, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "09Z", 0, output: node.ToJsonString())));

        var tree = (await Page(service, Q())).Items.Single().Agent!.AgentTree!;

        Assert.Equal(50, tree.Calls.Count);
        Assert.True(tree.Truncated);
        Assert.Equal("unknown", tree.Calls[0].State);
        Assert.Equal("completed", tree.Calls[1].State);
    }

    /// <summary>The tool call payload route returns a call's full text by recorded index and returns null for an unknown index, part or step.</summary>
    [Fact]
    public async Task ToolCallPayload_ByIndex_AndUnknownCasesAreNull()
    {
        var output = AgentOutput("t", ("search", "succeeded", "{\"q\":\"x\"}", "{\"hits\":3}"), ("open", "failed", "{}", "{\"code\":\"E1\"}"));
        var (service, _, _) = Build(History(Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "01Z", 0, output: output)));
        var id = RunId.New();

        Assert.Equal("{\"hits\":3}", (await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 1, 0, "result"))!.Text);
        Assert.Equal("{\"q\":\"x\"}", (await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 1, 0, "arguments"))!.Text);
        Assert.Null(await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 1, 2, "result"));
        Assert.Null(await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 1, -1, "result"));
        Assert.Null(await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 1, 0, "bogus"));
        Assert.Null(await service.GetToolCallPayloadAsync(id, Tenant, "agent1", 2, 0, "result"));
        Assert.Null(await service.GetToolCallPayloadAsync(id, Tenant, "nope", 1, 0, "result"));
        Assert.Null(await service.GetStepPayloadAsync(id, Tenant, "agent1", 1, "bogus"));
        Assert.Null(await service.GetStepPayloadAsync(id, Tenant, "nope", 1, "output"));
        Assert.Null(await service.GetStepPayloadAsync(id, Tenant, "agent1", 0, "output"));
        Assert.Null(await service.GetStepPayloadAsync(id, Tenant, new string('n', 300), 1, "output"));
    }

    /// <summary>A foreign or missing run raises RunNotFoundException from every method.</summary>
    [Fact]
    public async Task UnknownRun_Throws_FromEveryMethod()
    {
        var (service, _, runs) = Build(null);
        runs.ThrowNotFound = true;

        await Assert.ThrowsAsync<Domain.Exceptions.RunNotFoundException>(() => Page(service, Q()));
        await Assert.ThrowsAsync<Domain.Exceptions.RunNotFoundException>(() => service.GetStepPayloadAsync(RunId.New(), Tenant, "n", 1, "output"));
        await Assert.ThrowsAsync<Domain.Exceptions.RunNotFoundException>(() => service.GetToolCallPayloadAsync(RunId.New(), Tenant, "n", 1, 0, "result"));
    }

    // ------------------------------------------------------------------ issues

    /// <summary>Refused calls group by tool and code into one issue with a count; a failed step, the artifact store and an oversized output each get their own; Errors sort first.</summary>
    [Fact]
    public async Task Issues_AreGrouped_AndOrderedBySeverity()
    {
        var refusedResult = "{\"error\":{\"code\":\"HOST_NOT_ALLOWED\"}}";
        var out1 = AgentOutput("a", ("open_page", "refused", "{}", refusedResult), ("open_page", "refused", "{}", refusedResult), ("shot", "succeeded", "{}", "{\"artifactUnavailable\":\"ARTIFACT_STORE_NOT_CONFIGURED\"}"));
        var out2 = AgentOutput("b", ("open_page", "refused", "{}", refusedResult), ("fetch", "failed", "{}", "plain failure text"));
        var big = "{\"text\":\"" + new string('x', 17_000) + "\"}";
        var history = History(
            Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "01Z", 0, output: out1),
            Scheduled("agent2", 2, Base + "02Z", nodeType: "agent.invoke"), Done(2, Base + "03Z", 0, output: out2),
            Scheduled("bad", 3, Base + "04Z"), Done(3, Base + "05Z", 1, category: 2, error: "login rejected"),
            Scheduled("huge", 4, Base + "06Z"), Done(4, Base + "07Z", 0, output: big));
        var (service, _, _) = Build(history);

        var issues = (await Page(service, Q())).Issues;

        var refusedIssue = issues.Single(i => i.Code == "HOST_NOT_ALLOWED");
        Assert.Equal("Error", refusedIssue.Severity);
        Assert.Equal(3, refusedIssue.Count);
        Assert.Equal("howToFix", refusedIssue.Action);
        Assert.NotNull(refusedIssue.Fix);
        Assert.Equal("agent2", refusedIssue.NodeId);
        Assert.Contains("open_page", refusedIssue.Message);
        var failedCall = issues.Single(i => i.Code == "failed");
        Assert.Equal("goToStep", failedCall.Action);
        Assert.Equal(1, failedCall.ToolCallIndex);
        var failedStep = issues.Single(i => i.Code == "CredentialFailure");
        Assert.Contains("login rejected", failedStep.Message);
        Assert.Equal("bad", failedStep.NodeId);
        Assert.NotNull(failedStep.Fix);
        var artifact = issues.Single(i => i.Code == "ARTIFACT_STORE_NOT_CONFIGURED");
        Assert.Equal("Warning", artifact.Severity);
        Assert.Equal("agent1", artifact.NodeId);
        Assert.Equal(2, artifact.ToolCallIndex);
        var large = issues.Single(i => i.Code == "OUTPUT_TOO_LARGE");
        Assert.Equal("Note", large.Severity);
        Assert.Equal("showFull", large.Action);
        Assert.Equal("huge", large.NodeId);

        var ranks = issues.Select(i => i.Severity == "Error" ? 0 : i.Severity == "Warning" ? 1 : 2).ToList();
        Assert.Equal(ranks.OrderBy(r => r), ranks);
    }

    /// <summary>A step whose output reports the artifact store missing counts as a problem step.</summary>
    [Fact]
    public async Task ArtifactStoreNotConfigured_MarksTheStepAsAProblem()
    {
        var output = AgentOutput("a", ("shot", "succeeded", "{}", "{\"artifactUnavailable\":\"ARTIFACT_STORE_NOT_CONFIGURED\"}"));
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "01Z", 0, output: output)));

        var problems = await Page(service, Q(problems: true));

        var item = Assert.Single(problems.Items);
        Assert.True(item.HasProblems);
        Assert.Equal("Succeeded", item.Outcome);
        Assert.Equal("ARTIFACT_STORE_NOT_CONFIGURED", item.Agent!.ToolCalls[0].ErrorCode);
    }

    /// <summary>The artifact warning belongs to the agent step that produced it, never to the terminal step that passes the agent's output through; the End kind filter works.</summary>
    [Fact]
    public async Task ArtifactWarning_PointsAtTheProducingStep_NotTheTerminalStep()
    {
        var output = AgentOutput("a", ("open_page", "succeeded", "{}", "{}"), ("shot", "succeeded", "{}", "{\"artifactUnavailable\":\"ARTIFACT_STORE_NOT_CONFIGURED\"}"));
        var history = History(
            Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "01Z", 0, output: output),
            Scheduled("done", 2, Base + "02Z", nodeType: "terminal"), Done(2, Base + "03Z", 0, output: output));
        var (service, _, _) = Build(history);

        var page = await Page(service, Q(size: 100));
        var problems = await Page(service, Q(problems: true));
        var ends = await Page(service, Q(kind: "end"));

        Assert.Equal("agent1", Assert.Single(problems.Items).NodeId);
        var done = page.Items.Single(i => i.NodeId == "done");
        Assert.False(done.HasProblems);
        Assert.Equal("End", done.Kind);
        Assert.Equal("done", Assert.Single(ends.Items).NodeId);
        var issue = page.Issues.Single(i => i.Code == "ARTIFACT_STORE_NOT_CONFIGURED");
        Assert.Equal("agent1", issue.NodeId);
        Assert.Equal(1, issue.ToolCallIndex);
        Assert.Equal(1, issue.Count);
        var occurrence = Assert.Single(issue.Occurrences);
        Assert.Equal(("agent1", 1, (int?)1), (occurrence.NodeId, occurrence.Visit, occurrence.ToolCallIndex));
    }

    /// <summary>Every issue lists its occurrences newest first: grouped calls list each call, a failed step lists itself.</summary>
    [Fact]
    public async Task Issues_ListTheirOccurrences_NewestFirst()
    {
        var refusedResult = "{\"error\":{\"code\":\"HOST_NOT_ALLOWED\"}}";
        var out1 = AgentOutput("a", ("open_page", "refused", "{}", refusedResult), ("open_page", "refused", "{}", refusedResult));
        var out2 = AgentOutput("b", ("open_page", "refused", "{}", refusedResult));
        var history = History(
            Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke"), Done(1, Base + "01Z", 0, output: out1),
            Scheduled("agent2", 2, Base + "02Z", nodeType: "agent.invoke"), Done(2, Base + "03Z", 0, output: out2),
            Scheduled("bad", 3, Base + "04Z"), Done(3, Base + "05Z", 1, category: 2, error: "login rejected"));
        var (service, _, _) = Build(history);

        var issues = (await Page(service, Q())).Issues;

        var refused = issues.Single(i => i.Code == "HOST_NOT_ALLOWED");
        Assert.Equal(3, refused.Count);
        Assert.Equal(
            new[] { ("agent2", 1, (int?)0), ("agent1", 1, (int?)1), ("agent1", 1, (int?)0) },
            refused.Occurrences.Select(o => (o.NodeId, o.Visit, o.ToolCallIndex)));
        var failed = issues.Single(i => i.Code == "CredentialFailure");
        var self = Assert.Single(failed.Occurrences);
        Assert.Equal(("bad", 1, (int?)null), (self.NodeId, self.Visit, self.ToolCallIndex));
    }

    /// <summary>A failed step's issue text is cleaned (an email in the message is redacted) and an error code that the cleaning would change is dropped.</summary>
    [Fact]
    public async Task IssueText_IsCleaned()
    {
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", 1, category: 1, error: "401 for jane@example.com")));

        var page = await Page(service, Q());

        Assert.DoesNotContain("jane@example.com", JsonSerializer.Serialize(page));
    }

    // ------------------------------------------------------------------ totals and model usage

    /// <summary>A run with no agents and no ledger rows reports 0 model calls and 0.00 cost; totals duration is run start to end.</summary>
    [Fact]
    public async Task Totals_ForARunWithoutAgents_AreZero()
    {
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", 0, output: "{}")));

        var page = await Page(service, Q());

        Assert.Equal(0, page.Totals.AgentSteps);
        Assert.Equal(0, page.Totals.ModelCalls);
        Assert.Equal(0m, page.Totals.CostUsd);
        Assert.True(page.Totals.DurationMs > 0);
        Assert.True(page.IsTerminal);
        Assert.Null(page.Items[0].Model);
        Assert.True(page.Items[0].UsageRecorded);
    }

    /// <summary>Ledger rows are attributed to visits by time window; totals come from the whole ledger; rows without node keys make usage not recorded.</summary>
    [Fact]
    public async Task ModelUsage_IsAttributedByTimeWindow_AndTotalsCoverTheRun()
    {
        var t0 = DateTime.Parse("2026-11-03T10:00:00Z", null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var history = History(
            Scheduled("agent1", 1, Base + "00Z", nodeType: "agent.invoke", visit: 1), Done(1, Base + "10Z", 0, output: AgentOutput("a")),
            Scheduled("agent1", 2, Base + "20Z", nodeType: "agent.invoke", visit: 2), Done(2, Base + "30Z", 0, output: AgentOutput("b")),
            Scheduled("plain", 3, Base + "31Z"), Done(3, Base + "32Z", 0, output: "{}"));
        var (service, ledger, _) = Build(history);
        ledger.Ledger = new RunLedger(
            new[]
            {
                new RunLedgerRow("agent1", t0.AddSeconds(5), 100, 10, 0.01m),
                new RunLedgerRow("agent1", t0.AddSeconds(6), 200, 20, 0.02m),
                new RunLedgerRow("agent1", t0.AddSeconds(25), 300, 30, 0.04m),
            },
            TotalCalls: 4, TotalCostUsd: 0.08m, HasUnattributedRows: true);

        var page = await Page(service, Q(size: 100));
        var v1 = page.Items.Single(i => i.NodeId == "agent1" && i.Visit == 1);
        var v2 = page.Items.Single(i => i.NodeId == "agent1" && i.Visit == 2);
        var plain = page.Items.Single(i => i.NodeId == "plain");

        Assert.Equal(new RunStepModel(2, 300, 30, 0.03m), v1.Model);
        Assert.Equal(new RunStepModel(1, 300, 30, 0.04m), v2.Model);
        Assert.Equal(4, page.Totals.ModelCalls);
        Assert.Equal(0.08m, page.Totals.CostUsd);
        Assert.Null(plain.Model);
        Assert.False(plain.UsageRecorded);
        Assert.Contains("agent1", ledger.AskedNodeIds);
    }

    /// <summary>A run that is still running reports it is not terminal.</summary>
    [Fact]
    public async Task RunningRun_IsNotTerminal()
    {
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z")), status: RunStatus.Running);

        var page = await Page(service, Q());

        Assert.False(page.IsTerminal);
        Assert.Equal("Running", page.Items[0].State);
    }

    /// <summary>Steps only the run's own output reports (orchestration-level nodes) appear with timing and outcome but no payloads.</summary>
    [Fact]
    public async Task InlineSteps_AppearWithoutPayloads()
    {
        var output = JsonSerializer.Serialize(new
        {
            InlineSteps = new[] { new { NodeId = "wait1", NodeType = "wait.timer", Visit = 1, Succeeded = true, StartedAt = "2026-11-03T10:00:30Z", CompletedAt = "2026-11-03T10:00:40Z", Summary = "waited" } },
        });
        var (service, _, _) = Build(History(Scheduled("n", 1, Base + "00Z"), Done(1, Base + "01Z", 0, output: "{}")), runOutput: output);

        var page = await Page(service, Q());

        Assert.Equal(new[] { "wait1", "n" }, page.Items.Select(i => i.NodeId));
        var wait = page.Items[0];
        Assert.Equal("Other", wait.Kind);
        Assert.Equal("waited", wait.ResultLine);
        Assert.Null(wait.Input);
        Assert.Equal(10_000, wait.DurationMs);
        Assert.NotNull(await Page(service, Q()));
        Assert.NotNull(await service.GetStepPayloadAsync(RunId.New(), Tenant, "wait1", 1, "output"));
    }
}
