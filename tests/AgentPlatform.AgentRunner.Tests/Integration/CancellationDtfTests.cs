// File: CancellationDtfTests.cs
// Proves cooperative cancel and the rejection ending (component-technical-specification.md section 22)
// under the Durable Task Framework: the REAL WorkflowOrchestration, REAL RunCleanupActivity and REAL
// HumanApprovalNodeExecutor over a real SQL-backed task hub in a private schema (see InProcessDtfHost's
// header). The only doubles are the leaf test executors and the approvals port the executor and cleanup
// activity call (RecordingApprovals); the HTTP client behind that port and the Approvals API itself are
// covered by ServiceTokenAndApprovalsClientTests and the Approvals API integration tests.
//
// Observed behaviour, not internals: what ran, what did not, how the run ended, and what cleanup was
// asked to close. Cancel is cooperative - it is honoured BETWEEN activities (and promptly while the run
// waits on a timer, an approval, or a retry back-off) - so a test that cancels during a node expects
// that node to finish and nothing after it to start.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Collections.Concurrent;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using DurableTask.Core;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Records approval task creation and the cleanup call; stands in only for the Approvals HTTP API.</summary>
public sealed class RecordingApprovals : IApprovalTaskService
{
    private readonly ConcurrentQueue<Guid> _created = new();
    private readonly ConcurrentQueue<Guid> _cleaned = new();

    private readonly ConcurrentDictionary<Guid, byte> _failCleanupFor = new();

    /// <summary>Makes cleanup for this run fail the way an unreachable Approvals API does, with a message that names an internal host.</summary>
    public void FailCleanupFor(Guid runId) => _failCleanupFor[runId] = 0;

    /// <summary>The internal-looking text the failing cleanup throws; a test asserts it never reaches a run output.</summary>
    public const string CleanupFailureDetail = "connect ECONNREFUSED approvals-internal.corp.local:5443 (service token eyJhbGciOi...)";

    /// <summary>When true, task creation fails like an unauthorised or unreachable Approvals API.</summary>
    public bool FailCreates { get; set; }

    /// <summary>Run ids a task was created for.</summary>
    public IReadOnlyCollection<Guid> Created => _created.ToArray();

    /// <summary>Run ids cleanup closed tasks for, one entry per call.</summary>
    public IReadOnlyCollection<Guid> Cleaned => _cleaned.ToArray();

    /// <inheritdoc />
    public Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request)
    {
        if (FailCreates)
        {
            throw new HttpRequestException("Response status code does not indicate success: 401 (Unauthorized).");
        }

        _created.Enqueue(request.RunId.Value);
        return Task.FromResult(ApprovalTaskId.New());
    }

    /// <inheritdoc />
    public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) =>
        throw new NotSupportedException("The Runner never resolves approvals.");

    /// <inheritdoc />
    public Task<int> CancelForRunAsync(RunId runId)
    {
        if (_failCleanupFor.ContainsKey(runId.Value))
        {
            throw new HttpRequestException(CleanupFailureDetail);
        }

        _cleaned.Enqueue(runId.Value);
        return Task.FromResult(1);
    }
}

/// <summary>Starts one shared in-process host with the approvals port wired.</summary>
public sealed class CancellationHostFixture : IAsyncLifetime
{
    /// <summary>The shared invocation log.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The recording approvals port.</summary>
    public RecordingApprovals Approvals { get; } = new();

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
        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log), approvalTaskService: Approvals);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await Rows.DisposeAsync();
    }
}

/// <summary>Cancel and rejection behaviour of the orchestration.</summary>
public sealed class CancellationDtfTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    public CancellationDtfTests(CancellationHostFixture fixture) => _fx = fixture;

    private async Task<(Guid RunId, Guid WorkflowId, Guid VersionId)> SeedAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges, Guid? workflowId = null)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (wf, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, workflowId ?? Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        return (Guid.NewGuid(), wf, ver);
    }

    private async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + LoadedMachine.Bound(TimeSpan.FromSeconds(30));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(100);
        }
    }

    private bool Ran(Guid runId, string nodeId) => _fx.Log.For(nodeId).Any(r => r.RunId == runId);

    // ------------------------------------------------------------------ running

    /// <summary>Cancelled during a node: that node finishes, the next never starts, the run ends Cancelled and cleanup runs once.</summary>
    [Fact]
    public async Task Cancel_DuringARunningNode_StopsBeforeTheNextNode_AndCleansUp()
    {
        var (runId, _, ver) = await SeedAsync("slow",
            new[] { N("slow", "test.slow", ("SleepSeconds", "4")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("slow", "next"), E("next", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => Ran(runId, "slow"), "the slow node to start");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Equal(RunEndClassifier.CancellationRequested, outcome.Output.CancelReason);
        Assert.False(outcome.Output.Succeeded);
        Assert.False(Ran(runId, "next"));
        Assert.Equal(new[] { runId }, _fx.Approvals.Cleaned.Where(r => r == runId));
    }

    /// <summary>A repeated cancel event is ignored: the run still ends Cancelled once and cleanup runs once.</summary>
    [Fact]
    public async Task Cancel_RaisedTwice_CleansUpOnce()
    {
        var (runId, _, ver) = await SeedAsync("slow",
            new[] { N("slow", "test.slow", ("SleepSeconds", "3")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("slow", "next"), E("next", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => Ran(runId, "slow"), "the slow node to start");
        await _fx.Host.RaiseCancelAsync(runId);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Single(_fx.Approvals.Cleaned.Where(r => r == runId));
    }

    /// <summary>A run that was never cancelled still completes normally and cleanup never runs for it (nothing regressed for ordinary runs).</summary>
    [Fact]
    public async Task NoCancel_RunCompletesNormally_WithoutCleanup()
    {
        var (runId, _, ver) = await SeedAsync("a",
            new[] { N("a", "test.echo"), N("end", "terminal") },
            new[] { E("a", "end") });

        var outcome = await _fx.Host.RunAsync(runId, ver, "{}", RunTimeout);

        Assert.True(outcome.Output!.Succeeded);
        Assert.False(outcome.Output.Cancelled);
        Assert.DoesNotContain(runId, _fx.Approvals.Cleaned);
    }

    // ------------------------------------------------------------------ paused: timer, approval, retry

    /// <summary>Cancelled while waiting on a long durable timer: it ends promptly instead of waiting the timer out.</summary>
    [Fact]
    public async Task Cancel_WhileWaitingOnATimer_EndsPromptly()
    {
        var (runId, _, ver) = await SeedAsync("before",
            new[] { N("before", "test.echo"), N("pause", "wait.timer", ("Duration", "60"), ("Unit", "seconds")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("before", "pause"), E("pause", "after"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => Ran(runId, "before"), "the first node");
        await Task.Delay(1500);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.False(Ran(runId, "after"));
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(40), $"The run took {outcome.Elapsed.TotalSeconds:F0}s; it waited the timer out instead of cancelling.");
    }

    /// <summary>Cancelled while paused on an approval: the run ends Cancelled, cleanup closes the pending task, and a late approval event changes nothing.</summary>
    [Fact]
    public async Task Cancel_WhileWaitingOnAnApproval_EndsCancelled_AndClosesTheTasks()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[] { N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("gate", "after"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => _fx.Approvals.Created.Contains(runId), "the approval task to be created");
        await Task.Delay(1000);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Equal(RunEndClassifier.CancellationRequested, outcome.Output.CancelReason);
        Assert.False(Ran(runId, "after"));
        Assert.Single(_fx.Approvals.Cleaned.Where(r => r == runId));
    }

    /// <summary>
    /// Cleanup that still fails after its retries does not stop the run ending Cancelled, but the stored output carries
    /// only the fixed message: the failure detail (an internal host, token text) is not echoed into it.
    /// </summary>
    [Fact]
    public async Task Cancel_WhenCleanupKeepsFailing_EndsCancelled_WithAFixedMessageOnly()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[] { N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")), N("end", "terminal") },
            new[] { E("gate", "end") });
        _fx.Approvals.FailCleanupFor(runId);

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => _fx.Approvals.Created.Contains(runId), "the approval task to be created");
        await Task.Delay(1000);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Equal(WorkflowOrchestration.CleanupFailedSummary, outcome.Output.OutputSummary);
        Assert.DoesNotContain("approvals-internal", outcome.RawOutput!, StringComparison.Ordinal);
        Assert.DoesNotContain("ECONNREFUSED", outcome.RawOutput!, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJ", outcome.RawOutput!, StringComparison.Ordinal);
    }

    /// <summary>Cancelled during a retry back-off: it ends promptly and the node is not attempted again.</summary>
    [Fact]
    public async Task Cancel_DuringRetryBackoff_StopsRetrying()
    {
        var (runId, _, ver) = await SeedAsync("flaky",
            new[] { N("flaky", "test.flaky", ("FailTimes", "99"), ("MaxAttempts", "5"), ("BackoffSeconds", "30")), N("end", "terminal") },
            new[] { E("flaky", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => Ran(runId, "flaky"), "the first attempt");
        await Task.Delay(1500);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Single(_fx.Log.For("flaky").Where(r => r.RunId == runId));
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(25), $"The run took {outcome.Elapsed.TotalSeconds:F0}s; it sat out the back-off.");
    }

    // ------------------------------------------------------------------ branches and loops

    /// <summary>Cancelled while parallel branches are running: no branch starts a further node and the join continuation never runs.</summary>
    [Fact]
    public async Task Cancel_DuringParallelBranches_StopsEveryBranch()
    {
        var (runId, _, ver) = await SeedAsync("fork",
            new[]
            {
                N("fork", "parallel.fork"),
                N("left1", "test.slow", ("SleepSeconds", "4")), N("left2", "test.echo"),
                N("right1", "test.slow", ("SleepSeconds", "4")), N("right2", "test.echo"),
                N("join", "parallel.join"), N("after", "test.echo"), N("end", "terminal"),
            },
            new[] { E("fork", "left1"), E("fork", "right1"), E("left1", "left2"), E("right1", "right2"), E("left2", "join"), E("right2", "join"), E("join", "after"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => Ran(runId, "left1") && Ran(runId, "right1"), "both branches to start");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.False(Ran(runId, "left2"));
        Assert.False(Ran(runId, "right2"));
        Assert.False(Ran(runId, "after"));
        Assert.Single(_fx.Approvals.Cleaned.Where(r => r == runId));
    }

    /// <summary>Cancelled mid for-each: remaining iterations are not started and the after-loop node never runs.</summary>
    [Fact]
    public async Task Cancel_DuringForEach_StopsRemainingIterations()
    {
        var (runId, _, ver) = await SeedAsync("loop",
            new[] { N("loop", "loop.foreach", ("Source", "input"), ("Path", "xs")), N("body", "test.slow", ("SleepSeconds", "1")), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("loop", "body", "OnSuccess"), E("body", "loop"), E("loop", "after", "Always"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{\"xs\":[1,2,3,4,5,6,7,8,9,10]}");
        await WaitUntilAsync(() => Ran(runId, "body"), "the first iteration");
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.True(_fx.Log.For("body").Count(r => r.RunId == runId) < 10, "every iteration ran; the loop did not stop.");
        Assert.False(Ran(runId, "after"));
    }

    // ------------------------------------------------------------------ sub-workflows

    /// <summary>Cancelling the parent stops its child sub-workflow too: the child (waiting on a long timer) is told to stop, the parent returns promptly, and only the parent cleans up.</summary>
    [Fact]
    public async Task Cancel_Parent_StopsTheChildSubWorkflow_AndOnlyTheParentCleansUp()
    {
        var (_, childWorkflowId, _) = await SeedAsync("childWait",
            new[] { N("childWait", "wait.timer", ("Duration", "120"), ("Unit", "seconds")), N("cend", "terminal") },
            new[] { E("childWait", "cend") });
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWorkflowId.ToString())), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("call", "after"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await Task.Delay(4000); // let the parent start the child and the child start its timer
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.False(Ran(runId, "after"));
        Assert.True(outcome.Elapsed < TimeSpan.FromSeconds(60), $"The run took {outcome.Elapsed.TotalSeconds:F0}s; the child's 120s timer was waited out.");
        Assert.Single(_fx.Approvals.Cleaned.Where(r => r == runId));
    }

    /// <summary>
    /// The documented limit for runs started BEFORE this build (CancellationAware off): the parent still ends
    /// Cancelled at its next boundary, but its child sub-workflow cannot be told to stop (changing the child's
    /// instance id would break replay), so the parent waits for the child to finish first.
    /// </summary>
    [Fact]
    public async Task Cancel_RunStartedBeforeThisBuild_StillEndsCancelled_ButWaitsForItsChild()
    {
        var (_, childWorkflowId, _) = await SeedAsync("childWait",
            new[] { N("childWait", "wait.timer", ("Duration", "8"), ("Unit", "seconds")), N("cend", "terminal") },
            new[] { E("childWait", "cend") });
        var (runId, _, ver) = await SeedAsync("call",
            new[] { N("call", "workflow.call", ("TargetWorkflowId", childWorkflowId.ToString())), N("after", "test.echo"), N("end", "terminal") },
            new[] { E("call", "after"), E("after", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", cancellationAware: false);
        await Task.Delay(3000);
        await _fx.Host.RaiseCancelAsync(runId);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.False(Ran(runId, "after"));
        Assert.True(outcome.Elapsed >= TimeSpan.FromSeconds(7), $"Ended after {outcome.Elapsed.TotalSeconds:F0}s; expected to wait out the 8s child.");
    }

    // ------------------------------------------------------------------ rejection (C3)

    /// <summary>A rejected approval whose path ends at a Failed terminal ends the run Cancelled, with the rejection as the reason.</summary>
    [Fact]
    public async Task Rejection_EndingAtAFailedTerminal_EndsCancelled()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("decide", "decision", ("Field", "decision"), ("Operator", "Equals"), ("ExpectedValue", "Approved")),
                N("done", "terminal"), N("rejected", "terminal", ("Outcome", "Failed")),
            },
            new[] { E("gate", "decide"), E("decide", "done", "OnSuccess"), E("decide", "rejected", "OnFailure") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => _fx.Approvals.Created.Contains(runId), "the approval task");
        await Task.Delay(1000);
        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Rejected");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Cancelled);
        Assert.Equal(RunEndClassifier.ApprovalRejected, outcome.Output.CancelReason);
        Assert.DoesNotContain(runId, _fx.Approvals.Cleaned);
    }

    /// <summary>The same rejection routed to a Succeeded terminal stays a normal completion: the author chose that ending.</summary>
    [Fact]
    public async Task Rejection_RoutedToASucceededTerminal_StaysCompleted()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("decide", "decision", ("Field", "decision"), ("Operator", "Equals"), ("ExpectedValue", "Approved")),
                N("done", "terminal"), N("notified", "terminal"),
            },
            new[] { E("gate", "decide"), E("decide", "done", "OnSuccess"), E("decide", "notified", "OnFailure") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => _fx.Approvals.Created.Contains(runId), "the approval task");
        await Task.Delay(1000);
        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Rejected");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.False(outcome.Output!.Cancelled);
        Assert.True(outcome.Output.Succeeded);
    }

    /// <summary>An approved decision completes the run normally.</summary>
    [Fact]
    public async Task Approval_Approved_CompletesNormally()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("decide", "decision", ("Field", "decision"), ("Operator", "Equals"), ("ExpectedValue", "Approved")),
                N("done", "terminal"), N("rejected", "terminal", ("Outcome", "Failed")),
            },
            new[] { E("gate", "decide"), E("decide", "done", "OnSuccess"), E("decide", "rejected", "OnFailure") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitUntilAsync(() => _fx.Approvals.Created.Contains(runId), "the approval task");
        await Task.Delay(1000);
        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Approved");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Succeeded);
        Assert.False(outcome.Output.Cancelled);
        Assert.Equal("done", outcome.Output.FinalNodeId);
    }

    /// <summary>
    /// Records what STILL happens when an approval task cannot be created (the reproduced defect: a 401 from the
    /// Approvals API). The approval node fails, and a graph whose edge from it is "Always" routes onward to the
    /// decision node exactly as authored; the decision node then throws with its own, misleading message and the engine ends the run Failed. This is the
    /// graph's edge semantics, not the Runner's, and is unchanged by this chunk - the real error is on the approval
    /// node's step in the timeline (and the task is no longer failing for auth reasons: see the live proof).
    /// </summary>
    [Fact]
    public async Task ApprovalCreationFailure_WithAnAlwaysEdge_StillRoutesOnToTheDecisionNode()
    {
        var (runId, _, ver) = await SeedAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("decide", "decision", ("Field", "decision"), ("Operator", "Equals"), ("ExpectedValue", "Approved")),
                N("done", "terminal"), N("rejected", "terminal", ("Outcome", "Failed")),
            },
            new[] { E("gate", "decide"), E("decide", "done", "OnSuccess"), E("decide", "rejected", "OnFailure") });

        _fx.Approvals.FailCreates = true;
        try
        {
            // The decision node throws on a missing payload, so the engine itself ends the run Failed (the
            // host reports that as an InvalidOperationException carrying the engine's failure text).
            var crashed = await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.Host.RunAsync(runId, ver, "{}", RunTimeout));
            Assert.Contains("Decision node cannot evaluate field", crashed.Message);
            Assert.Empty(_fx.Approvals.Created.Where(r => r == runId));
        }
        finally
        {
            _fx.Approvals.FailCreates = false;
        }
    }

    /// <summary>The event name the Gateway raises is pinned: a rename on either side would make cancel silently do nothing.</summary>
    [Fact]
    public void CancelEventName_IsPinned() => Assert.Equal("RunCancelRequested", WorkflowOrchestration.RunCancelRequestedEventName);
}
