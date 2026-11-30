// File: ControlFlowDtfTests.cs
// Proves each new orchestration-level node type actually works under the Durable Task Framework -
// real WorkflowOrchestration, real SQL-backed task hub, real registry rows, real graph source and
// real sub-workflow resolver (see InProcessDtfHost's header for exactly which collaborators are
// real and which are test leaf executors). Every test asserts on OBSERVED behaviour (what ran, how
// often, in what order, with what elapsed time, with what final output), not on internals.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;

using AgentPlatform.AgentRunner.Tests.TestSupport;

using DurableTask.Core;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Starts one shared in-process DTF host for the whole class.</summary>
public sealed class ControlFlowHostFixture : IAsyncLifetime
{
    /// <summary>The shared invocation log.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <summary>The workflows and runs the class seeds in the fixed Test Main tenant; removed when the fixture is disposed (queue step 16).</summary>
    public SqlTestSupport.RowSet Rows { get; } = new();

    /// <summary>The fixed Test Main tenant, which owns every workflow these tests seed.</summary>
    public Guid TenantId { get; private set; }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        TenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log));
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await Rows.DisposeAsync();
    }
}

/// <summary>DTF-backed behavioural tests for wait, fork/join, for-each, sub-workflow and retry/timeout.</summary>
public sealed class ControlFlowDtfTests : IClassFixture<ControlFlowHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly ControlFlowHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public ControlFlowDtfTests(ControlFlowHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow and picks a fresh run id for it.</summary>
    private async Task<(Guid RunId, Guid WorkflowId, Guid VersionId)> SeedAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, Guid? workflowId = null)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (wf, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, workflowId ?? Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        return (Guid.NewGuid(), wf, ver);
    }

    /// <summary>Parses the run's final output payload.</summary>
    private static JsonElement Payload(RunOutcome outcome) => JsonDocument.Parse(outcome.Output!.OutputPayloadJson!).RootElement;

    // ------------------------------------------------------------------ baseline

    /// <summary>A graph using none of the new features still runs exactly as before (guards the refactor of the main loop).</summary>
    [Fact]
    public async Task LinearGraph_WithoutAnyNewNodeType_RunsAsBefore()
    {
        var (runId, _, ver) = await SeedAsync("a",
            new[] { N("a", "test.echo"), N("b", "test.echo"), N("end", "terminal") },
            new[] { E("a", "b"), E("b", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded);
        Assert.Equal("end", outcome.Output.FinalNodeId);
        Assert.Equal(new[] { "a", "b" }, _fx.Log.Records.Where(r => r.RunId == runId).Select(r => r.NodeId));
    }

    // ------------------------------------------------------------------ wait

    /// <summary>The wait node holds the run for the configured time on a durable timer, then continues and passes data through.</summary>
    [Fact]
    public async Task Wait_HoldsRunForConfiguredDuration_ThenContinues_AndPassesPayloadThrough()
    {
        var (runId, _, ver) = await SeedAsync("before",
            new[] { N("before", "test.echo"), N("pause", "wait.timer", ("Duration", "3"), ("Unit", "seconds")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("before", "pause"), E("pause", "after"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded);
        var before = _fx.Log.For("before").Single(r => r.RunId == runId);
        var after = _fx.Log.For("after").Single(r => r.RunId == runId);
        Assert.True(after.AtUtc - before.AtUtc >= TimeSpan.FromSeconds(2.5), $"after ran only {(after.AtUtc - before.AtUtc).TotalSeconds:F1}s after before; the 3s durable timer did not hold the run.");
        Assert.Equal("{\"node\":\"before\"}", after.PreviousOutput); // wait is transparent to data flow
    }

    /// <summary>A bad Duration fails the node with a Validation error (routable with OnFailure) instead of crashing the run.</summary>
    [Fact]
    public async Task Wait_InvalidDuration_FailsNodeAndRoutesOnFailure()
    {
        var (runId, _, ver) = await SeedAsync("pause",
            new[] { N("pause", "wait.timer", ("Duration", "-4")), N("ok", "test.echo"), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("pause", "ok", "OnSuccess"), E("pause", "handler", "OnFailure"), E("ok", "end"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Empty(_fx.Log.For("ok").Where(r => r.RunId == runId));
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
    }

    // ------------------------------------------------------------------ fork / join

    /// <summary>Branches run at the SAME time (a barrier inside both would deadlock a sequential walk), the join waits for both, runs the continuation once, and merges outputs.</summary>
    [Fact]
    public async Task ForkJoin_RunsBranchesConcurrently_JoinWaitsForAll_ContinuesOnce()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[]
            {
                N("fork", "parallel.fork"),
                N("left", "test.gate", ("Barrier", "x"), ("Parties", "2")),
                N("right", "test.gate", ("Barrier", "x"), ("Parties", "2")),
                N("join", "parallel.join"),
                N("after", "test.echo"),
                N("end", "terminal")
            },
            new[] { E("fork", "left"), E("fork", "right"), E("left", "join"), E("right", "join"), E("join", "after"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Single(_fx.Log.For("after").Where(r => r.RunId == runId));

        var joinPayload = JsonDocument.Parse(_fx.Log.For("after").Single(r => r.RunId == runId).PreviousOutput!).RootElement;
        var branches = joinPayload.GetProperty("branches").EnumerateArray().Select(b => b.GetProperty("nodeId").GetString()).ToList();
        Assert.Equal(new[] { "left", "right" }, branches);
    }

    /// <summary>Three branches of unequal length: the join still waits for the slowest, and the post-join node runs exactly once.</summary>
    [Fact]
    public async Task ForkJoin_UnequalBranchLengths_JoinWaitsForSlowest()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[]
            {
                N("fork", "parallel.fork"),
                N("fast", "test.echo"),
                N("slow", "test.slow", ("SleepSeconds", "3")),
                N("mid1", "test.echo"), N("mid2", "test.echo"),
                N("join", "parallel.join"),
                N("after", "test.echo"),
                N("end", "terminal")
            },
            new[] { E("fork", "fast"), E("fork", "slow"), E("fork", "mid1"), E("mid1", "mid2"), E("fast", "join"), E("slow", "join"), E("mid2", "join"), E("join", "after"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        var after = _fx.Log.For("after").Single(r => r.RunId == runId);
        var fast = _fx.Log.For("fast").Single(r => r.RunId == runId);
        Assert.True(after.AtUtc - fast.AtUtc >= TimeSpan.FromSeconds(2.5), "join did not wait for the slow branch");
    }

    /// <summary>
    /// Failure policy: a failing branch lets its sibling finish (wait-all), the join is NOT executed,
    /// and the fork's OnFailure edge takes over.
    /// </summary>
    [Fact]
    public async Task ForkJoin_BranchFails_SiblingStillFinishes_JoinSkipped_ForkOnFailureEdgeTaken()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[]
            {
                N("fork", "parallel.fork"),
                N("bad", "test.fail"),
                N("good", "test.slow", ("SleepSeconds", "2")),
                N("join", "parallel.join"),
                N("after", "test.echo"),
                N("handler", "test.echo"),
                N("end", "terminal")
            },
            new[] { E("fork", "bad"), E("fork", "good"), E("fork", "handler", "OnFailure"), E("bad", "join", "OnSuccess"), E("good", "join"), E("join", "after"), E("after", "end"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Single(_fx.Log.For("good").Where(r => r.RunId == runId)); // sibling was allowed to run to completion
        Assert.Empty(_fx.Log.For("after").Where(r => r.RunId == runId)); // join never released
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
    }

    /// <summary>With no OnFailure edge on the fork, a failed branch fails the whole run, naming the branch.</summary>
    [Fact]
    public async Task ForkJoin_BranchFails_NoHandler_RunEndsFailed()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("bad", "test.fail"), N("good", "test.echo"), N("join", "parallel.join"), N("end", "terminal") },
            new[] { E("fork", "bad"), E("fork", "good"), E("bad", "join", "OnSuccess"), E("good", "join"), E("join", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("fork", outcome.Output.FinalNodeId);
        Assert.Contains("bad", outcome.Output.OutputSummary);
    }

    /// <summary>A fork with a single branch is rejected at runtime too (defence in depth behind Studio's validation).</summary>
    [Fact]
    public async Task Fork_WithOnlyOneBranch_FailsWithValidationMessage()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("only", "test.echo"), N("end", "terminal") },
            new[] { E("fork", "only"), E("only", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Empty(_fx.Log.For("only").Where(r => r.RunId == runId));
    }

    // ------------------------------------------------------------------ for-each

    /// <summary>Iterates a collection from the RUN INPUT: body runs once per item, in order, with the item payload; the after-loop node runs once with the collected outputs.</summary>
    [Fact]
    public async Task ForEach_OverRunInput_RunsBodyPerItem_ThenContinuesAfterLoop()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "orders")), N("body", "test.echo"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop"), E("loop", "after", "Always"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{\"orders\":[{\"id\":10},{\"id\":20},{\"id\":30}]}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);

        var bodyRuns = _fx.Log.For("body").Where(r => r.RunId == runId).ToList();
        Assert.Equal(3, bodyRuns.Count);
        Assert.Equal(new[] { 10, 20, 30 }, bodyRuns.Select(r => JsonDocument.Parse(r.PreviousOutput!).RootElement.GetProperty("id").GetInt32()));
        Assert.Equal(new[] { 0, 1, 2 }, bodyRuns.Select(r => JsonDocument.Parse(r.PreviousOutput!).RootElement.GetProperty("index").GetInt32()));
        Assert.Equal(new[] { 1, 2, 3 }, bodyRuns.Select(r => r.VisitCount)); // visit counts keep rising across iterations

        var afterInput = JsonDocument.Parse(_fx.Log.For("after").Single(r => r.RunId == runId).PreviousOutput!).RootElement;
        Assert.Equal(3, afterInput.GetProperty("count").GetInt32());
        Assert.Equal(3, afterInput.GetProperty("items").GetArrayLength());
    }

    /// <summary>Iterates a collection taken from the PREVIOUS node's output via a dotted path.</summary>
    [Fact]
    public async Task ForEach_OverPreviousNodeOutput_UsesPath()
    {
        var (runId, _, ver) = await SeedAsync("src",
            new[] { N("src", "test.emit", ("Json", "{\"result\":{\"tags\":[\"a\",\"b\"]}}")), N("loop", "loop.foreach", ("Path", "result.tags")), N("body", "test.echo"), N("end", "terminal") },
            new[] { E("src", "loop"), E("loop", "body", "OnSuccess"), E("body", "loop"), E("loop", "end", "Always") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        var items = _fx.Log.For("body").Where(r => r.RunId == runId).Select(r => JsonDocument.Parse(r.PreviousOutput!).RootElement.GetProperty("item").GetString()).ToList();
        Assert.Equal(new[] { "a", "b" }, items);
    }

    /// <summary>A collection bigger than MaxItems fails the node (never silently truncates) and the body never runs.</summary>
    [Fact]
    public async Task ForEach_CollectionAboveMaxItems_FailsWithoutRunningBody()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs"), ("MaxItems", "2")), N("body", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop"), E("loop", "end", "Always") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{\"xs\":[1,2,3]}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Empty(_fx.Log.For("body").Where(r => r.RunId == runId));
    }

    /// <summary>A failing iteration stops the loop (fail-fast), the after-loop Always edge is NOT followed, and the OnFailure edge is.</summary>
    [Fact]
    public async Task ForEach_IterationFails_StopsLoop_RoutesOnFailureOnly()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.fail"), N("after", "test.echo"), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop", "OnSuccess"), E("loop", "after", "Always"), E("loop", "handler", "OnFailure"), E("after", "end"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{\"xs\":[1,2,3]}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Single(_fx.Log.For("body").Where(r => r.RunId == runId)); // stopped after the first failing iteration
        Assert.Empty(_fx.Log.For("after").Where(r => r.RunId == runId));
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
    }

    /// <summary>An empty collection is a legitimate zero-iteration loop that simply continues.</summary>
    [Fact]
    public async Task ForEach_EmptyCollection_SkipsBody_Continues()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.echo"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop"), E("loop", "after", "Always"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{\"xs\":[]}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Empty(_fx.Log.For("body").Where(r => r.RunId == runId));
        Assert.Single(_fx.Log.For("after").Where(r => r.RunId == runId));
    }

    // ------------------------------------------------------------------ sub-workflow

    /// <summary>The parent starts the child's PROMOTED version as a sub-orchestration, waits for it, and continues with the child's output.</summary>
    [Fact]
    public async Task SubWorkflow_RunsChildPromotedVersion_AndReturnsItsOutput()
    {
        var (_, childWf, _) = await SeedAsync("c1",
            new[] { N("c1", "transform.set", ("Fields", "node = c1")), N("cend", "terminal") },
            new[] { E("c1", "cend") });
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("call", "after", "OnSuccess"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Contains("\"node\":\"c1\"", _fx.Log.For("after").Single(r => r.RunId == runId).PreviousOutput); // child output flowed on
    }

    /// <summary>A child that ends Failed fails the calling node; an OnFailure edge handles it.</summary>
    [Fact]
    public async Task SubWorkflow_ChildFails_CallerRoutesOnFailure()
    {
        var (_, childWf, _) = await SeedAsync("c1",
            new[] { N("c1", "terminal", ("Outcome", "Failed")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("call", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
    }

    /// <summary>
    /// A child may only hold node types proven not to act under the parent's identity. Anything else,
    /// including a node type added later, is refused before it runs, so the parent's credentials and
    /// LLM transcript cannot be reached through a sub-workflow.
    /// </summary>
    [Theory]
    [InlineData("test.echo")]
    [InlineData("toolkit.http")]
    [InlineData("notify.webhook")]
    [InlineData("harness.turn")]
    [InlineData("a.node.type.added.later")]
    public async Task SubWorkflow_ChildHoldingANodeOutsideTheAllowList_IsRefusedBeforeItRuns(string nodeType)
    {
        var (_, childWf, _) = await SeedAsync("c1",
            new[] { N("c1", nodeType), N("cend", "terminal") },
            new[] { E("c1", "cend") });
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("end", "terminal") },
            new[] { E("call", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("cannot contain", outcome.RawOutput);
        Assert.Empty(_fx.Log.For("c1").Where(r => r.RunId == runId));
    }

    /// <summary>A node budget stops loops nested inside loops, whose per-level limits multiply into hundreds of thousands of executions.</summary>
    [Fact]
    public async Task NestedLoops_StopAtTheRunWideNodeBudget()
    {
        var (runId, _, ver) = await SeedAsync("outer",
            new[]
            {
                N("outer", "loop.foreach", ("Source", "input"), ("Path", "xs"), ("MaxItems", "200")),
                N("inner", "loop.foreach", ("Source", "input"), ("Path", "xs"), ("MaxItems", "200")),
                N("body", "transform.set", ("Fields", "n = 1")),
                N("end", "terminal")
            },
            new[] { E("outer", "inner", "OnSuccess"), E("inner", "body", "OnSuccess"), E("body", "inner"), E("inner", "outer"), E("outer", "end") });
        var input = "{\"xs\":[" + string.Join(",", Enumerable.Range(0, 200)) + "]}";

        var outcome = await _fx.Host.RunAsync(runId, ver, input, RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("node limit", outcome.RawOutput);
    }

    /// <summary>A workflow calling ITSELF is refused at runtime without starting anything.</summary>
    [Fact]
    public async Task SubWorkflow_TargetingItself_IsRefused()
    {
        var selfId = Guid.NewGuid();
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", selfId.ToString())), N("end", "terminal") },
            new[] { E("call", "end", "OnSuccess") },
            workflowId: selfId);

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("cannot call itself", outcome.Output.OutputSummary);
    }

    /// <summary>A target with nothing promoted fails the node cleanly.</summary>
    [Fact]
    public async Task SubWorkflow_UnpromotedTarget_Fails()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var unpromoted = Guid.NewGuid();
        await SeedWorkflowAsync(connection, _fx.TenantId, unpromoted, "c1", new[] { N("c1", "test.echo") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>(), promote: false, rows: _fx.Rows);
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", unpromoted.ToString())), N("end", "terminal") },
            new[] { E("call", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("no promoted version", outcome.Output.OutputSummary);
    }

    /// <summary>A workflow owned by ANOTHER tenant is indistinguishable from "not promoted" - tenant isolation (A01).</summary>
    [Fact]
    public async Task SubWorkflow_OtherTenantsWorkflow_IsNotCallable()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var otherTenant = FixedTestData.AcmeCorp; // the fixed "other tenant" (queue step 16); the foreign workflow is removed with the fixture rows
        var foreign = Guid.NewGuid();
        await SeedWorkflowAsync(connection, otherTenant, foreign, "c1", new[] { N("c1", "test.echo") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>(), rows: _fx.Rows);
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", foreign.ToString())), N("end", "terminal") },
            new[] { E("call", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Empty(_fx.Log.For("c1").Where(r => r.RunId == runId));
    }

    /// <summary>Mutual recursion A -> B -> A is stopped at the first level, because a child may not hold workflow.call.</summary>
    [Fact]
    public async Task SubWorkflow_MutualRecursion_IsRefusedBecauseCallsDoNotNest()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, aVer) = await SeedWorkflowAsync(connection, _fx.TenantId, a, "call", new[] { N("call", "workflow.call", ("TargetWorkflowId", b.ToString())), N("end", "terminal") }, new[] { E("call", "end", "OnSuccess") }, rows: _fx.Rows);
        await SeedWorkflowAsync(connection, _fx.TenantId, b, "call", new[] { N("call", "workflow.call", ("TargetWorkflowId", a.ToString())), N("end", "terminal") }, new[] { E("call", "end", "OnSuccess") }, rows: _fx.Rows);

        var outcome = await _fx.Host.RunAsync(Guid.NewGuid(), aVer, "{}", RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Contains("cannot contain a 'workflow.call' node", outcome.RawOutput);
    }

    // ------------------------------------------------------------------ retry / timeout

    /// <summary>A node failing twice then succeeding is retried with durable backoff and ends Succeeded after exactly 3 attempts.</summary>
    [Fact]
    public async Task Retry_FlakyNode_SucceedsOnThirdAttempt_AfterBackoff()
    {
        var (runId, _, ver) = await SeedAsync("flaky",
            new[] { N("flaky", "test.flaky", ("FailTimes", "2"), ("MaxAttempts", "3"), ("BackoffSeconds", "1")), N("end", "terminal") },
            new[] { E("flaky", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        var attempts = _fx.Log.For("flaky").Where(r => r.RunId == runId).OrderBy(r => r.AtUtc).ToList();
        Assert.Equal(3, attempts.Count);
        // backoff 1s then 2s (doubling) between attempts
        Assert.True(attempts[1].AtUtc - attempts[0].AtUtc >= TimeSpan.FromSeconds(0.9));
        Assert.True(attempts[2].AtUtc - attempts[1].AtUtc >= TimeSpan.FromSeconds(1.8));
    }

    /// <summary>When every attempt fails, the policy gives up after MaxAttempts and the node's failure routes normally.</summary>
    [Fact]
    public async Task Retry_ExhaustsAttempts_ThenFailureRoutes()
    {
        var (runId, _, ver) = await SeedAsync("bad",
            new[] { N("bad", "test.flaky", ("FailTimes", "99"), ("MaxAttempts", "2"), ("BackoffSeconds", "0")), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("bad", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Equal(2, _fx.Log.For("bad").Count(r => r.RunId == runId));
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
    }

    /// <summary>A Validation-category failure is never retried even with attempts remaining.</summary>
    [Fact]
    public async Task Retry_ValidationFailure_IsNotRetried()
    {
        var (runId, _, ver) = await SeedAsync("bad",
            new[] { N("bad", "test.invalid", ("MaxAttempts", "5"), ("BackoffSeconds", "0")), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("bad", "handler", "OnFailure"), E("handler", "end") });

        await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(1, _fx.Log.For("bad").Count(r => r.RunId == runId));
    }

    /// <summary>
    /// A node that outlives TimeoutSeconds fails as timed-out and the run moves on to its OnFailure
    /// route right away (asserted via when the handler executed). DTF itself only reports the
    /// instance Completed once the abandoned 30s activity returns, so total elapsed time is not
    /// asserted - see WorkflowOrchestration.ControlFlow.cs's RETRY / TIMEOUT note.
    /// </summary>
    [Fact]
    public async Task Timeout_SlowNode_FailsPastDeadline_AndRoutesOnFailure()
    {
        var (runId, _, ver) = await SeedAsync("slow",
            new[] { N("slow", "test.slow", ("SleepSeconds", "30"), ("TimeoutSeconds", "2")), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("slow", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.Single(_fx.Log.For("handler").Where(r => r.RunId == runId));
        var slowStart = _fx.Log.For("slow").Single(r => r.RunId == runId).AtUtc;
        var handlerRan = _fx.Log.For("handler").Single(r => r.RunId == runId).AtUtc;
        Assert.True(handlerRan - slowStart < TimeSpan.FromSeconds(15), $"handler ran {(handlerRan - slowStart).TotalSeconds:F1}s after the slow node started (elapsed total {outcome.Elapsed.TotalSeconds:F1}s); the 2s timeout did not fire.");
        Assert.True(outcome.Output!.Succeeded); // handler path ended at the terminal
    }

    /// <summary>A node finishing inside its timeout is unaffected.</summary>
    [Fact]
    public async Task Timeout_FastNode_Succeeds()
    {
        var (runId, _, ver) = await SeedAsync("fast",
            new[] { N("fast", "test.echo", ("TimeoutSeconds", "20")), N("end", "terminal") },
            new[] { E("fast", "end", "OnSuccess") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
    }
}
