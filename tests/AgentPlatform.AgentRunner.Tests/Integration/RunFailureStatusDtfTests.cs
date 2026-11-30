// File: RunFailureStatusDtfTests.cs
// Proves build-run-failure-status against the real thing: the REAL WorkflowOrchestration (started with FailureStopsRun, as the
// Gateway now starts every run), REAL LoadGraph / NodeExecution / RecordRunEnd activities and the REAL SqlRunStatusRecorder over a
// real SQL-backed task hub, writing execution.RunHistory and execution.RunOutputs. Every case asserts what was OBSERVED: which
// steps ran, the recorded status, and the failed step, reason and category the run carries. The only doubles are the leaf
// test executors. A run started WITHOUT the flag keeps the old walk, which two cases here pin.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Tests.TestSupport;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Behaviour of a run whose step fails, with the flag on (and, for the pinned old behaviour, off).</summary>
public sealed class RunFailureStatusDtfTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host (approvals port wired).</summary>
    public RunFailureStatusDtfTests(CancellationHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow and a Queued run row for it, as the Gateway leaves it at dispatch.</summary>
    private async Task<(Guid RunId, Guid WorkflowId, Guid VersionId)> SeedAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, bool queuedRow = true)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (wf, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        var runId = Guid.NewGuid();
        if (queuedRow)
        {
            await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, ver, _fx.Rows);
            await using var queue = connection.CreateCommand();
            queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
            queue.Parameters.AddWithValue("@R", runId);
            await queue.ExecuteNonQueryAsync();
        }

        return (runId, wf, ver);
    }

    /// <summary>Reads the recorded status and failure columns of a run.</summary>
    private static async Task<(string Status, string? ErrorCategory, string? ErrorDetail, bool HasOutput)> ReadRowAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Status, o.ErrorCategory, o.ErrorDetail, o.RunId FROM execution.RunHistory r " +
            "LEFT JOIN execution.RunOutputs o ON o.RunId = r.RunId WHERE r.RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), !reader.IsDBNull(3));
    }

    private static async Task WaitForStatusAsync(Guid runId, string status)
    {
        var deadline = DateTime.UtcNow + LoadedMachine.Bound(TimeSpan.FromSeconds(45));
        while ((await ReadRowAsync(runId)).Status != status)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Run {runId} never showed {status}; it shows {(await ReadRowAsync(runId)).Status}.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>Starts a flagged run, waits for it and returns its outcome.</summary>
    private async Task<RunOutcome> RunFlaggedAsync(Guid runId, Guid ver, string input = "{}", bool edgeExclusive = true)
    {
        await _fx.Host.StartAsync(runId, ver, input, failureStopsRun: true, failureEdgeExclusive: edgeExclusive);
        return await _fx.Host.WaitAsync(runId, RunTimeout);
    }

    private bool Ran(Guid runId, string nodeId) => _fx.Log.For(nodeId).Any(r => r.RunId == runId);

    /// <summary>A first step that fails on a binding error stops the run Failed, naming the step and the property; the row carries the category and message.</summary>
    [Fact]
    public async Task FirstStepBindingError_RecordsFailed_WithStepAndReason()
    {
        var (runId, _, ver) = await SeedAsync("shape",
            new[] { N("shape", "transform.set", ("Fields", "k = {{input.missing}}")), N("end", "terminal") },
            new[] { E("shape", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("shape", outcome.Output.FailedNodeId);
        Assert.Equal("shape", outcome.Output.FailedNodeName);
        Assert.Equal("Validation", outcome.Output.FailureCategory);
        Assert.Contains("missing", outcome.Output.FailureReason);
        var row = await ReadRowAsync(runId);
        Assert.Equal("Failed", row.Status);
        Assert.Equal("Validation", row.ErrorCategory);
        Assert.Equal(outcome.Output.FailureReason, row.ErrorDetail);
        Assert.False(Ran(runId, "end"));
    }

    /// <summary>The 2026-11-27 case: a step fails, an Always edge leads on. The Always edge is not followed; the later step never runs.</summary>
    [Fact]
    public async Task StepFails_ThenAlwaysEdge_StopsTheRun_LaterStepDoesNotRun()
    {
        var (runId, _, ver) = await SeedAsync("read",
            new[] { N("read", "test.fail"), N("each", "test.echo"), N("end", "terminal") },
            new[] { E("read", "each", "Always"), E("each", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Equal("read", outcome.Output!.FinalNodeId);
        Assert.Equal("read", outcome.Output.FailedNodeId);
        Assert.Equal("ToolFailure", outcome.Output.FailureCategory);
        Assert.True(Ran(runId, "read"));
        Assert.False(Ran(runId, "each"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>The same graph WITHOUT the flag keeps the old behaviour: the Always edge carries on and the run reads Completed.</summary>
    [Fact]
    public async Task SameGraph_FlagOff_KeepsOldBehaviour_AlwaysEdgeCarriesOn_Completed()
    {
        var (runId, _, ver) = await SeedAsync("read",
            new[] { N("read", "test.fail"), N("each", "test.echo"), N("end", "terminal") },
            new[] { E("read", "each", "Always"), E("each", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(Ran(runId, "each"));
        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A run that ends on a failing terminal without the flag is still Completed with Succeeded=false (the pinned old behaviour).</summary>
    [Fact]
    public async Task TerminalFailed_FlagOff_StaysCompleted()
    {
        var (runId, _, ver) = await SeedAsync("bad",
            new[] { N("bad", "terminal", ("Outcome", "Failed")) }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        await _fx.Host.StartAsync(runId, ver, "{}");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A failed step with an OnFailure edge is handled: the walk follows it and the run is Completed.</summary>
    [Fact]
    public async Task StepFails_WithOnFailureEdge_FollowsIt_Completed()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail"), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("work", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.True(Ran(runId, "handler"));
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>With both an OnFailure and an Always edge, the first eligible edge in declaration order wins, exactly as before.</summary>
    [Fact]
    public async Task StepFails_WithOnFailureThenAlways_TakesFirstDeclaredEdge()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail"), N("handler", "test.echo"), N("other", "test.echo"), N("end", "terminal") },
            new[] { E("work", "handler", "OnFailure"), E("work", "other", "Always"), E("handler", "end"), E("other", "end") });

        await RunFlaggedAsync(runId, ver);

        Assert.True(Ran(runId, "handler"));
        Assert.False(Ran(runId, "other"));
    }

    /// <summary>The fix/always-onerror case: the Always edge is declared BEFORE the OnFailure edge, the step fails, and only the OnFailure branch runs.</summary>
    [Fact]
    public async Task StepFails_AlwaysDeclaredBeforeOnFailure_TakesOnlyTheOnFailureEdge()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail"), N("handler", "test.echo"), N("other", "test.echo"), N("end", "terminal") },
            new[] { E("work", "other", "Always"), E("work", "handler", "OnFailure"), E("handler", "end"), E("other", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.True(Ran(runId, "handler"));
        Assert.False(Ran(runId, "other"));
        Assert.Null(outcome.Output!.FailedNodeId);
    }

    /// <summary>Replay gate: a run started without FailureEdgeExclusive keeps declaration order (the Always edge declared first wins).</summary>
    [Fact]
    public async Task StepFails_AlwaysDeclaredBeforeOnFailure_FlagOff_KeepsDeclarationOrder()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail"), N("handler", "test.echo"), N("other", "test.echo"), N("end", "terminal") },
            new[] { E("work", "other", "Always"), E("work", "handler", "OnFailure"), E("handler", "end"), E("other", "end") });

        await RunFlaggedAsync(runId, ver, edgeExclusive: false);

        Assert.True(Ran(runId, "other"));
        Assert.False(Ran(runId, "handler"));
    }

    /// <summary>ContinueOnFailure with both an Always and an OnFailure edge: the OnFailure edge alone is taken.</summary>
    [Fact]
    public async Task ContinueOnFailure_AlwaysAndOnFailure_TakesOnlyOnFailure()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("ContinueOnFailure", "true")), N("handler", "test.echo"), N("other", "test.echo"), N("end", "terminal") },
            new[] { E("work", "other", "Always"), E("work", "handler", "OnFailure"), E("handler", "end"), E("other", "end") });

        await RunFlaggedAsync(runId, ver);

        Assert.True(Ran(runId, "handler"));
        Assert.False(Ran(runId, "other"));
    }

    /// <summary>A success with both an Always and an OnFailure edge still takes the Always edge (the OnFailure edge never matches a success).</summary>
    [Fact]
    public async Task StepSucceeds_AlwaysAndOnFailure_TakesAlways()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.echo"), N("handler", "test.echo"), N("other", "test.echo"), N("end", "terminal") },
            new[] { E("work", "other", "Always"), E("work", "handler", "OnFailure"), E("handler", "end"), E("other", "end") });

        await RunFlaggedAsync(runId, ver);

        Assert.True(Ran(runId, "other"));
        Assert.False(Ran(runId, "handler"));
    }

    /// <summary>ContinueOnFailure: the failing step is logged as failed, the walk continues along its Always edge, and the run is Completed.</summary>
    [Fact]
    public async Task ContinueOnFailure_FailingStep_NextAlwaysStepRuns_Completed_StepLoggedFailed()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("ContinueOnFailure", "true")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("work", "next", "Always"), E("next", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.True(outcome.Output!.Succeeded, outcome.Output.OutputSummary);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.True(Ran(runId, "next"));
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);

        // The failed step is still in the step log (the engine history the Gateway's timeline reads).
        var history = await _fx.Host.GetHistoryJsonAsync(runId);
        Assert.Contains("\\\"Status\\\":1", history); // a NodeResult with Status Failed (1) is recorded for the step
    }

    /// <summary>ContinueOnFailure does not follow an OnSuccess edge (that means success); with no eligible edge the run ends Completed.</summary>
    [Fact]
    public async Task ContinueOnFailure_NoEligibleEdge_EndsCompleted()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("ContinueOnFailure", "true")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("work", "next", "OnSuccess"), E("next", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.False(Ran(runId, "next"));
        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A decision's "no" answer is routing, not a failure: the run ends Completed (output Succeeded=false), never Failed.</summary>
    [Fact]
    public async Task DecisionNo_IsNotAFailure_Completed()
    {
        var (runId, _, ver) = await SeedAsync("src",
            new[] { N("src", "test.emit", ("Json", "{\"x\":\"1\"}")), N("decide", "decision", ("Field", "x"), ("Operator", "Equals"), ("ExpectedValue", "2")) },
            new[] { E("src", "decide") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A decision's "no" answer followed by an Always edge still continues (it is not an unhandled failure).</summary>
    [Fact]
    public async Task DecisionNo_ThenAlwaysEdge_Continues()
    {
        var (runId, _, ver) = await SeedAsync("src",
            new[] { N("src", "test.emit", ("Json", "{\"x\":\"1\"}")), N("decide", "decision", ("Field", "x"), ("Operator", "Equals"), ("ExpectedValue", "2")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("src", "decide"), E("decide", "after", "Always"), E("after", "end") });

        await RunFlaggedAsync(runId, ver);

        Assert.True(Ran(runId, "after"));
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A terminal the author configured to end Failed is a business outcome (owner 2026-11-28): the run is Completed with Succeeded=false and the terminal's summary as the reason, never Failed.</summary>
    [Fact]
    public async Task TerminalConfiguredFailed_StaysCompleted_AsABusinessOutcome()
    {
        var (runId, _, ver) = await SeedAsync("bad",
            new[] { N("bad", "terminal", ("Outcome", "Failed")) }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Null(outcome.Output.FailureCategory);
        Assert.False(outcome.Output.Succeeded);
        Assert.Equal("bad", outcome.Output.FinalNodeId);
        Assert.Contains("bad", outcome.Output.OutputSummary);
        var row = await ReadRowAsync(runId);
        Assert.Equal("Completed", row.Status);
        Assert.Null(row.ErrorCategory);
    }

    /// <summary>An approval rejection that ends on a failed terminal stays Cancelled; Cancelled beats Failed.</summary>
    [Fact]
    public async Task RejectedApproval_StaysCancelled_NotFailed()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("end", "terminal", ("Outcome", "Failed")),
            },
            new[] { E("gate", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", failureStopsRun: true);
        await WaitForStatusAsync(runId, "Paused");
        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Rejected");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A cancel that arrives while a failing step waits to retry ends the run Cancelled, not Failed.</summary>
    [Fact]
    public async Task CancelDuringAFailingRun_IsCancelled()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("MaxAttempts", "3"), ("BackoffSeconds", "30")), N("end", "terminal") },
            new[] { E("work", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", failureStopsRun: true);
        await WaitForStatusAsync(runId, "Retrying");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A child that fails fails the calling node; with no handler the parent run is Failed at the call node.</summary>
    [Fact]
    public async Task SubWorkflowFails_NoHandler_ParentFailsAtTheCallNode()
    {
        var (_, childWf, _) = await SeedAsync("c1",
            new[] { N("c1", "transform.set", ("Fields", "k = {{input.missing}}")), N("cend", "terminal") },
            new[] { E("c1", "cend") }, queuedRow: false);
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("call", "after", "Always"), E("after", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Equal("call", outcome.Output!.FailedNodeId);
        Assert.Contains("c1", outcome.Output.FailureReason);
        Assert.False(Ran(runId, "after"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A child that fails is handled by the caller's OnFailure edge, and by ContinueOnFailure on the call node.</summary>
    [Fact]
    public async Task SubWorkflowFails_HandledByOnFailureEdge_OrContinueOnFailure_Completed()
    {
        var (_, childWf, _) = await SeedAsync("c1",
            new[] { N("c1", "terminal", ("Outcome", "Failed")) }, Array.Empty<SqlTestSupport.GraphEdgeSeed>(), queuedRow: false);
        var (handledRun, _, handledVer) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString())), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("call", "handler", "OnFailure"), E("handler", "end") });
        var (continuedRun, _, continuedVer) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWf.ToString()), ("ContinueOnFailure", "true")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("call", "after", "Always"), E("after", "end") });

        var handled = await RunFlaggedAsync(handledRun, handledVer);
        var continued = await RunFlaggedAsync(continuedRun, continuedVer);

        Assert.Null(handled.Output!.FailedNodeId);
        Assert.Null(continued.Output!.FailedNodeId);
        Assert.True(Ran(handledRun, "handler"));
        Assert.True(Ran(continuedRun, "after"));
        Assert.Equal("Completed", (await ReadRowAsync(handledRun)).Status);
        Assert.Equal("Completed", (await ReadRowAsync(continuedRun)).Status);
    }

    /// <summary>A failed fork branch fails the fork; with no OnFailure edge the run stops Failed at the fork (siblings still finish).</summary>
    [Fact]
    public async Task ForkBranchFails_NoHandler_RunStopsFailedAtTheFork()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("bad", "test.fail"), N("good", "test.echo"), N("join", "parallel.join"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("fork", "bad"), E("fork", "good"), E("bad", "join"), E("good", "join"), E("join", "after"), E("after", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Equal("fork", outcome.Output!.FailedNodeId);
        Assert.Contains("branch", outcome.Output.FailureReason);
        Assert.True(Ran(runId, "good"));
        Assert.False(Ran(runId, "after"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A failed fork branch is handled by the fork's OnFailure edge; the run is Completed.</summary>
    [Fact]
    public async Task ForkBranchFails_WithOnFailureEdge_Completed()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("bad", "test.fail"), N("good", "test.echo"), N("join", "parallel.join"), N("handler", "test.echo"), N("end", "terminal") },
            new[] { E("fork", "bad"), E("fork", "good"), E("bad", "join"), E("good", "join"), E("join", "end"), E("fork", "handler", "OnFailure"), E("handler", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.True(Ran(runId, "handler"));
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A for-each iteration that fails fails the loop; the after-loop Always edge is not followed and the run stops Failed at the loop.</summary>
    [Fact]
    public async Task ForEachIterationFails_NoHandler_RunStopsFailedAtTheLoop()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.fail"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop", "OnSuccess"), E("loop", "after", "Always"), E("after", "end") });

        var outcome = await RunFlaggedAsync(runId, ver, "{\"xs\":[1,2,3]}");

        Assert.Equal("loop", outcome.Output!.FailedNodeId);
        Assert.Contains("iteration 1/3", outcome.Output.FailureReason);
        Assert.Single(_fx.Log.For("body").Where(r => r.RunId == runId));
        Assert.False(Ran(runId, "after"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A for-each body with a failing step followed by an Always edge back to the loop no longer carries on: the first failure stops the run.</summary>
    [Fact]
    public async Task ForEachBodyStepFails_AlwaysLoopBack_DoesNotCarryOn()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.fail"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop", "Always"), E("loop", "end", "Always") });

        var outcome = await RunFlaggedAsync(runId, ver, "{\"xs\":[1,2,3]}");

        Assert.Equal("loop", outcome.Output!.FailedNodeId);
        Assert.Single(_fx.Log.For("body").Where(r => r.RunId == runId));
    }

    /// <summary>
    /// A cancel that arrives while a step's only attempt is still running, and that attempt then fails with a genuine category,
    /// ends the run Cancelled (a requested cancel beats the failure that landed after it), and the next step never runs.
    /// </summary>
    [Fact]
    public async Task CancelWhileAFailingStepIsInFlight_FinalAttemptFails_EndsCancelled()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("MaxAttempts", "1"), ("SleepSeconds", "4")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("work", "next", "Always"), E("next", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", failureStopsRun: true);
        await WaitForStatusAsync(runId, "Running");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(Ran(runId, "work"));
        Assert.True(outcome.Output!.Cancelled);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.False(Ran(runId, "next"));
        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>The same race when the failing step is the LAST step (nothing after it would reach the cancel check): still Cancelled.</summary>
    [Fact]
    public async Task CancelWhileTheLastStepIsInFlight_ItFails_EndsCancelled()
    {
        var (runId, _, ver) = await SeedAsync("work",
            new[] { N("work", "test.fail", ("MaxAttempts", "1"), ("SleepSeconds", "4")) },
            Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        await _fx.Host.StartAsync(runId, ver, "{}", failureStopsRun: true);
        await WaitForStatusAsync(runId, "Running");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Null(outcome.Output.FailedNodeId);
        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>
    /// Pinned: ContinueOnFailure on the LAST step of a for-each body (no edge after it) does not rescue the loop. A failed last
    /// step with no edge still counts as the iteration failing, so the loop fails at iteration 1 and the run stops Failed at the loop.
    /// </summary>
    [Fact]
    public async Task ContinueOnFailure_OnLastStepOfAForEachBody_StillFailsTheLoop()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.fail", ("ContinueOnFailure", "true")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("loop", "after", "Always"), E("after", "end") });

        var outcome = await RunFlaggedAsync(runId, ver, "{\"xs\":[1,2]}");

        Assert.Equal("loop", outcome.Output!.FailedNodeId);
        Assert.Contains("iteration 1/2", outcome.Output.FailureReason);
        Assert.Single(_fx.Log.For("body").Where(r => r.RunId == runId));
        Assert.False(Ran(runId, "after"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>
    /// Pinned: ContinueOnFailure on the last step of a fork branch with NO edge after it (a branch that ends without a join) still
    /// fails the fork, so the run stops Failed at the fork. (With an Always edge on to the join the failure IS handled; see the next test.)
    /// </summary>
    [Fact]
    public async Task ContinueOnFailure_OnLastStepOfAForkBranch_NoEdgeAfterIt_StillFailsTheFork()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("bad", "test.fail", ("ContinueOnFailure", "true")), N("good", "test.echo") },
            new[] { E("fork", "bad"), E("fork", "good") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Equal("fork", outcome.Output!.FailedNodeId);
        Assert.Contains("branch 1", outcome.Output.FailureReason);
        Assert.True(Ran(runId, "good"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>ContinueOnFailure on a branch's failing step with an Always edge to the join is handled: the branch reaches the join and the run Completes.</summary>
    [Fact]
    public async Task ContinueOnFailure_OnForkBranchStep_WithAlwaysEdgeToJoin_IsHandled_Completed()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[] { N("fork", "parallel.fork"), N("bad", "test.fail", ("ContinueOnFailure", "true")), N("good", "test.echo"), N("join", "parallel.join"), N("end", "terminal") },
            new[] { E("fork", "bad"), E("fork", "good"), E("bad", "join", "Always"), E("good", "join"), E("join", "end") });

        var outcome = await RunFlaggedAsync(runId, ver);

        Assert.Null(outcome.Output!.FailedNodeId);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A failure inside an inner for-each within an outer for-each stops at the first failing iteration; the run is Failed at the OUTER loop, and the reason names the inner loop, its iteration and the failing body step.</summary>
    [Fact]
    public async Task NestedForEach_InnerBodyFails_RunFailsAtOuterLoop_ReasonNamesInnerLoopAndStep()
    {
        var (runId, _, ver) = await SeedAsync("outer",
            new[] { N("outer", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("inner", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.fail"), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("outer", "inner", "OnSuccess"), E("inner", "body", "OnSuccess"), E("body", "inner", "OnSuccess"), E("inner", "outer", "Always"), E("outer", "after", "Always"), E("after", "end") });

        var outcome = await RunFlaggedAsync(runId, ver, "{\"xs\":[1,2]}");

        Assert.Equal("outer", outcome.Output!.FailedNodeId);
        Assert.Contains("For-each 'outer' stopped at iteration 1/2", outcome.Output.FailureReason);
        Assert.Contains("'inner' failed", outcome.Output.FailureReason);
        Assert.Single(_fx.Log.For("body").Where(r => r.RunId == runId));
        Assert.False(Ran(runId, "after"));
        Assert.Equal("Failed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>The real recorder writes the failure columns with a final status, the first record wins, and a plain RecordAsync leaves them empty.</summary>
    [Fact]
    public async Task Recorder_RecordFinal_WritesCategoryAndDetail_FirstWins_PlainRecordLeavesThemNull()
    {
        var recorder = new AgentPlatform.AgentRunner.Infrastructure.ExternalServices.SqlRunStatusRecorder(SqlTestSupport.ConnectionString);
        var (withFailure, _, _) = await SeedAsync("end", new[] { N("end", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());
        var (plain, _, _) = await SeedAsync("end", new[] { N("end", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        Assert.True(await recorder.RecordFinalAsync(withFailure.ToString(), AgentPlatform.AgentRunner.Application.Models.RecordedRunStatus.Failed, "{\"a\":1}", "ToolFailure", "It broke", default));
        Assert.False(await recorder.RecordFinalAsync(withFailure.ToString(), AgentPlatform.AgentRunner.Application.Models.RecordedRunStatus.Failed, "{\"a\":2}", "Other", "Later", default));
        Assert.True(await recorder.RecordAsync(plain.ToString(), AgentPlatform.AgentRunner.Application.Models.RecordedRunStatus.Completed, "{}", default));

        var first = await ReadRowAsync(withFailure);
        Assert.Equal(("Failed", "ToolFailure", "It broke"), (first.Status, first.ErrorCategory, first.ErrorDetail));
        var second = await ReadRowAsync(plain);
        Assert.Equal("Completed", second.Status);
        Assert.Null(second.ErrorCategory);
        Assert.Null(second.ErrorDetail);
    }

    /// <summary>The failed step's message is the step's own: first line only, so a multi-line (stack-trace-like) message never reaches the stored detail.</summary>
    [Fact]
    public void FailureReasonText_KeepsFirstLineOnly_AndCaps()
    {
        Assert.Equal("boom", AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration.FailureReasonText("boom\n   at Foo.Bar()\n   at Baz()"));
        Assert.StartsWith("The step failed", AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration.FailureReasonText("  "));
        var capped = AgentPlatform.AgentRunner.Infrastructure.Orchestration.WorkflowOrchestration.FailureReasonText(new string('x', 900));
        Assert.Equal(503, capped.Length);
    }
}
