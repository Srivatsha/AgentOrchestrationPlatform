// File: WorkflowReplayTests.cs
// THE single most important test class in this whole chunk (per its own SKILL.md Definition of
// Done): hard-kills a REAL, separately-started AgentPlatform.AgentRunner.Worker.exe process
// mid-orchestration, restarts it under a brand-new OS process identity, and confirms the SAME DTF
// orchestration instance resumes and completes correctly - proven against every node type in the
// sample workflow (platform-flow-atlas.html §02), not just one:
//   - a Toolkit action node (real HttpApiConnector call, real Credential Broker checkout) - BOTH
//     before the human-approval wait (Start) AND after it resumes (PostApprovalHttp, added in
//     revision cycle 1 - see this header's own REVISION CYCLE 1 note below for why)
//   - a Harness+LLM action node (real AgentHarnessService + real LlmGateway + FakeLlmProviderClient),
//     visited TWICE via the loop-back edge
//   - both decision nodes ("Data valid?" and "Approved?")
//   - the loop-back Fix/Transform -> Validate edge itself
//   - the WaitForExternalEvent human-approval node (real ApprovalsHitl create + real DTF-backed
//     resolve, via ApprovalsHitlTestHost - see that file's own header for the disclosed upstream
//     auth gap this test works around entirely within this project, never by editing
//     ApprovalsHitl's own files)
//   - both terminals ("Completed" and "Rejected")
//
// GRAPH SHAPE (built once per test method, seeded as a real registry.WorkflowVersions row):
//
//   Start (toolkit.http, real GET https://api.github.com/zen)
//     --Always--> Validate (harness.turn)
//   Validate --Always--> DataValidDecision (decision: visitCount >= 2)
//     --OnFailure--> FixTransform (harness.turn) --Always--> Validate   [[ the loop-back edge ]]
//     --OnSuccess--> HumanApproval (approval.human)
//   HumanApproval --Always--> ApprovedDecision (decision: decision == "Approved")
//     --OnSuccess--> PostApprovalHttp (toolkit.http, real GET https://api.github.com/zen)   [[ added in revision cycle 1 ]]
//       --Always--> Completed (terminal)
//     --OnFailure--> Rejected (terminal, Outcome=Failed)
//
// REVISION CYCLE 1 (Nebula §4): before this revision, the sample graph's only Toolkit node (Start)
// ran BEFORE the human-approval wait, so every post-approval node was pure (decision/terminal) -
// "a real HTTP/credential-broker-backed node correctly executes after resuming from a durable
// wait" was never actually tested. PostApprovalHttp closes that gap on the Approved path only (the
// Rejected path still goes straight from ApprovedDecision to the Rejected terminal, unchanged) -
// see RunReplayScenarioAsync's own remarks for how the final-output assertion was adjusted because
// of it (the terminal's OutputPayloadJson on the Approved path now comes from PostApprovalHttp, not
// from ApprovedDecision directly).
//
// KILL POINTS: (1) immediately once DTF first reports the instance as dispatched - see
// RunReplayScenarioAsync's own remarks (REVISION CYCLE 1, Nebula §2) for why this is NOT guaranteed
// to land on any particular partial state, and is not asserted to; (2) once the human-approval
// node's real CreateAsync call has durably landed a real hitl.ApprovalTasks row (confirmed by
// direct query) - i.e. once the orchestration is genuinely suspended on WaitForExternalEvent -
// proving WorkflowOrchestration's own buffer-then-consume external-event mechanism (see that
// class's own header) survives a real process restart, not just a paused Task in memory.
namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using System.Text.Json;
using System.Text.RegularExpressions;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;

using Xunit;
using Xunit.Abstractions;

/// <summary>The replay proof: hard-kill/restart a real Worker process, across every node type in the sample workflow, for both terminal outcomes.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class WorkflowReplayTests : IAsyncLifetime
{
    private SqlTestSupport.RowSet? _rows; // holds the Test Isolation lock for the test (see SeedAsync): scope "invoke" and Approver users must be tenant-exclusive

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the workflow, run and approval task rows this test seeded in the fixed Test Isolation tenant and releases its lock (queue step 16).</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync()
    {
        if (_rows is not null)
        {
            await _rows.DisposeAsync();
        }
    }

    private static readonly SemaphoreSlim BuildGate = new(1, 1);
    private static bool _workerBuilt;

    private readonly CredentialBrokerProcessFixture _credentialBroker;
    private readonly ITestOutputHelper _output;

    /// <summary>Creates the test class with its shared Credential Broker process fixture and xunit's own per-test output sink.</summary>
    /// <param name="credentialBroker">The collection-shared real Credential Broker process this run's real Toolkit checkouts need.</param>
    /// <param name="output">
    /// xunit's own per-test output sink - used only to surface the kill-point-1 diagnostic (see
    /// RunReplayScenarioAsync's own remarks, REVISION CYCLE 1 / Nebula §2) for a human reviewing a
    /// test run, since that diagnostic is deliberately NOT an assertion (the partial state at kill
    /// point 1 is not guaranteed to be any particular value - see this file's own header).
    /// </param>
    public WorkflowReplayTests(CredentialBrokerProcessFixture credentialBroker, ITestOutputHelper output)
    {
        _credentialBroker = credentialBroker;
        _output = output;
    }

    /// <summary>Builds the real Worker project exactly once for the whole test run (subsequent calls are a cheap no-op check).</summary>
    private static async Task EnsureWorkerBuiltAsync()
    {
        await BuildGate.WaitAsync();
        try
        {
            if (!_workerBuilt)
            {
                WorkerProcessHandle.Build();
                _workerBuilt = true;
            }
        }
        finally
        {
            BuildGate.Release();
        }
    }

    /// <summary>
    /// Seeds the real prerequisite rows the sample workflow's own real node executors need: a
    /// tenant, its quota, a workflow version carrying the graph above, the "HttpApi"/"invoke"
    /// credential scope declaration the real Toolkit node's checkout requires, and the
    /// execution.RunHistory row both the Credential Broker's policy check and the real
    /// ApprovalsHitl host's own RunHistory join require.
    /// </summary>
    private async Task<(Guid RunId, Guid TenantId, Guid WorkflowVersionId, Guid AdminUserId)> SeedRealScenarioAsync()
    {
        _rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = FixedTestData.TestIsolation; // fixed tenant (queue step 16): no connection uses scope "invoke" and no Approver user gets approval mail
        await SqlTestSupport.SeedTenantQuotaAsync(connection, tenantId);
        var adminUserId = FixedTestData.Users.IsolationAdmin; // the fixed Admin of Test Isolation: the approver whose Admin persona satisfies the override-role check
        await SqlTestSupport.GrantRoleAsync(connection, tenantId, adminUserId, FixedTestData.Personas.Admin);

        var graphJson = SqlTestSupport.BuildGraphDocumentJson(
            "Start",
            new[]
            {
                new SqlTestSupport.GraphNodeSeed("Start", "toolkit.http", new Dictionary<string, string>
                {
                    ["Url"] = "https://api.github.com/zen",
                    ["Method"] = "GET"
                }),
                new SqlTestSupport.GraphNodeSeed("Validate", "harness.turn", new Dictionary<string, string>
                {
                    ["SystemInstructions"] = "Validate the extracted data."
                }),
                new SqlTestSupport.GraphNodeSeed("DataValidDecision", "decision", new Dictionary<string, string>
                {
                    ["Field"] = "visitCount",
                    ["Operator"] = "GreaterThanOrEqual",
                    ["ExpectedValue"] = "2"
                }),
                new SqlTestSupport.GraphNodeSeed("FixTransform", "harness.turn", new Dictionary<string, string>
                {
                    ["SystemInstructions"] = "Fix and transform the data."
                }),
                new SqlTestSupport.GraphNodeSeed("HumanApproval", "approval.human", new Dictionary<string, string>
                {
                    ["AssigneeRule"] = "role:Approver",
                    ["SlaWindowMinutes"] = "60"
                }),
                new SqlTestSupport.GraphNodeSeed("ApprovedDecision", "decision", new Dictionary<string, string>
                {
                    ["Field"] = "decision",
                    ["Operator"] = "Equals",
                    ["ExpectedValue"] = "Approved"
                }),
                // REVISION CYCLE 1 (Nebula §4): a real Toolkit node AFTER the human-approval wait,
                // on the Approved path only - proves a real HTTP/credential-broker-backed node
                // correctly executes after resuming from a durable WaitForExternalEvent, which
                // nothing in this graph previously exercised (Start's own Toolkit call happens
                // entirely BEFORE the wait).
                new SqlTestSupport.GraphNodeSeed("PostApprovalHttp", "toolkit.http", new Dictionary<string, string>
                {
                    ["Url"] = "https://api.github.com/zen",
                    ["Method"] = "GET"
                }),
                new SqlTestSupport.GraphNodeSeed("Completed", "terminal", new Dictionary<string, string>()),
                new SqlTestSupport.GraphNodeSeed("Rejected", "terminal", new Dictionary<string, string> { ["Outcome"] = "Failed" })
            },
            new[]
            {
                new SqlTestSupport.GraphEdgeSeed("e-start-validate", "Start", "Validate", "Always"),
                new SqlTestSupport.GraphEdgeSeed("e-validate-decision", "Validate", "DataValidDecision", "Always"),
                new SqlTestSupport.GraphEdgeSeed("e-decision-fix", "DataValidDecision", "FixTransform", "OnFailure"),
                new SqlTestSupport.GraphEdgeSeed("e-decision-approval", "DataValidDecision", "HumanApproval", "OnSuccess"),
                new SqlTestSupport.GraphEdgeSeed("e-fix-validate-LOOP", "FixTransform", "Validate", "Always"),
                new SqlTestSupport.GraphEdgeSeed("e-approval-approveddecision", "HumanApproval", "ApprovedDecision", "Always"),
                new SqlTestSupport.GraphEdgeSeed("e-approved-postapprovalhttp", "ApprovedDecision", "PostApprovalHttp", "OnSuccess"),
                new SqlTestSupport.GraphEdgeSeed("e-postapprovalhttp-completed", "PostApprovalHttp", "Completed", "Always"),
                new SqlTestSupport.GraphEdgeSeed("e-approved-rejected", "ApprovedDecision", "Rejected", "OnFailure")
            });

        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-replay-workflow-{Guid.NewGuid():N}", graphJson, _rows);
        await SqlTestSupport.SeedCredentialScopeDeclarationAsync(connection, workflowVersionId, "HttpApi", "invoke");

        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId, _rows);

        return (runId, tenantId, workflowVersionId, adminUserId);
    }

    /// <summary>Polls <c>hitl.ApprovalTasks</c> directly until a row exists for the given run - the real, durable side effect that only exists once the Human Approval node's first invocation has completed and the orchestrator has suspended on <c>WaitForExternalEvent</c>.</summary>
    private static async Task<Guid> WaitForRealApprovalTaskAsync(Guid runId, TimeSpan timeout)
    {
        timeout = LoadedMachine.Bound(timeout);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT TOP 1 ApprovalTaskId FROM hitl.ApprovalTasks WHERE RunId = @RunId ORDER BY CreatedAt DESC;";
            command.Parameters.AddWithValue("@RunId", runId);
            var result = await command.ExecuteScalarAsync();
            if (result is Guid taskId)
            {
                return taskId;
            }

            await Task.Delay(500).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"No hitl.ApprovalTasks row appeared for run {runId} within {timeout}.");
    }

    /// <summary>Counts non-overlapping occurrences of <paramref name="substring"/> across the merged, cross-instance <see cref="WorkerProcessHandle.RecentLogLines"/> - used to prove exactly which nodes actually ran (DTF never re-invokes a completed activity's body on replay - see NodeExecutionActivity.cs's own header) rather than just trusting the final terminal/output (see this file's own header, REVISION CYCLE 1 / Nebula's blocking finding).</summary>
    private static int CountLogOccurrences(string mergedLogs, string substring) =>
        Regex.Matches(mergedLogs, Regex.Escape(substring)).Count;

    /// <summary>
    /// The full replay proof, run twice with the SAME graph and node sequence - once resolving
    /// Approved (reaching the "Completed" terminal), once resolving Rejected (reaching the
    /// "Rejected" terminal) - so both of the sample workflow's terminals are proven through a real
    /// hard-kill/restart cycle, not just one.
    /// </summary>
    /// <param name="decisionCode">"Approved" or "Rejected" - the real human decision this run resolves with.</param>
    /// <param name="expectedFinalNodeId">The terminal node the run must reach for this decision.</param>
    /// <param name="expectedSucceeded">The expected <see cref="WorkflowRunOutput.Succeeded"/> value for that terminal.</param>
    /// <param name="approvalsHitlPort">A port dedicated to this scenario's own in-process ApprovalsHitl host.</param>
    private async Task RunReplayScenarioAsync(string decisionCode, string expectedFinalNodeId, bool expectedSucceeded, int approvalsHitlPort)
    {
        await EnsureWorkerBuiltAsync();

        var (runId, tenantId, workflowVersionId, adminUserId) = await SeedRealScenarioAsync();
        var taskHubName = $"agentrunner-replay-{Guid.NewGuid():N}";

        await using var approvalsHost = await ApprovalsHitlTestHost.StartAsync(approvalsHitlPort, tenantId, taskHubName);

        var dtfClient = new DtfTestClient(taskHubName);
        await using var worker = new WorkerProcessHandle(
            taskHubName,
            _credentialBroker.BaseAddress,
            approvalsHost.BaseAddress,
            workItemLockTimeoutSeconds: 10);

        // --- Instance 1: dispatch, then kill as early as DTF acknowledges the instance exists. ---
        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));

        await dtfClient.DispatchAsync(runId, workflowVersionId, inputPayloadJson: "{}");
        await dtfClient.WaitUntilRunningAsync(runId, TimeSpan.FromSeconds(30));

        // KILL POINT 1 DIAGNOSTIC (REVISION CYCLE 1, Nebula §2): DtfTestClient.WaitUntilRunningAsync
        // only confirms DTF has recorded SOME OrchestrationState row for this instance - which can
        // already be true the instant CreateOrchestrationInstanceAsync's own SQL write commits,
        // comfortably before the Start node's real HTTP call (or any node at all) has actually
        // begun executing. This kill point is NOT guaranteed to land on a "varied spread" of
        // partial progress - it may just as often land on zero completed nodes. Rather than assert
        // a specific count (which would make this test flaky, since the real value here is proving
        // replay-from-whatever-partial-state-exists, not any particular spread), this logs what
        // was actually observed, for a human reviewing a run to see the real distribution.
        var preKillOneSnapshot = worker.RecentLogLines.ToList();
        var nodesFinishedBeforeFirstKill = preKillOneSnapshot.Count(l => l.Contains("finished with status", StringComparison.Ordinal));
        _output.WriteLine(
            $"[Kill point 1 diagnostic] {nodesFinishedBeforeFirstKill} node execution(s) had logged a finished status before the first HardKill (this count is not asserted - see this method's own remarks).");
        foreach (var line in preKillOneSnapshot.Where(l => l.Contains("Executing node", StringComparison.Ordinal) || l.Contains("finished with status", StringComparison.Ordinal)))
        {
            _output.WriteLine($"[Kill point 1 diagnostic] {line}");
        }

        worker.HardKill();

        // --- Instance 2: restart under a brand-new process identity; confirm the run reaches the
        //     real, durable human-approval-task side effect - proving Start/Validate/
        //     DataValidDecision/FixTransform/Validate(loop-back)/DataValidDecision all replayed
        //     and re-progressed correctly after the hard kill. ---
        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));

        var approvalTaskId = await WaitForRealApprovalTaskAsync(runId, TimeSpan.FromSeconds(90));

        // GRACE PERIOD - NO LONGER LOAD-BEARING FOR THE EXTERNAL-EVENT RACE, KEPT FOR A NARROWER
        // REASON (REVISION CYCLE 1): this delay used to be the only thing standing between this
        // test and the external-event race Gamora found (an event raised before the orchestrator's
        // replay reached its WaitForExternalEvent call being silently lost forever - see
        // WorkflowOrchestration.cs's own header). WorkflowOrchestration's own buffer-then-consume
        // fix now handles that race unconditionally, regardless of this delay -
        // WorkflowOrchestrationExternalEventTests.cs proves the exact race deterministically,
        // without depending on timing this real multi-process test cannot reliably force anyway.
        // This delay is kept anyway, for a DIFFERENT, narrower reason: without it, kill #2 below
        // can land before the FIRST AwaitingExternalEvent activity result is durably recorded, in
        // which case HumanApprovalNodeExecutor's own disclosed, ACCEPTED non-idempotency (see that
        // class's own header) creates a SECOND real approval task on replay - which would add a
        // third HumanApproval invocation and make this method's own log-count assertions below
        // ("HumanApproval ... never more than twice") flaky rather than reliably correct. Removing
        // this delay would not reintroduce the hang this revision cycle fixed; it would only add
        // noise to this test's own invocation-count proof, so it stays.
        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);

        // The orchestration is now genuinely suspended on context.WaitForExternalEvent - kill
        // again here to prove WorkflowOrchestration's own buffer-then-consume external-event
        // mechanism (see that class's own header) survives a real process restart while genuinely
        // dehydrated, not just a paused in-memory Task.
        worker.HardKill();

        // --- Instance 3: restart again; resolve the real approval task (raising a real DTF
        //     external event via ApprovalsHitlTestHost's own DurableTaskWorkflowEventPublisher
        //     override), and confirm the run resumes and completes at the expected terminal. ---
        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));

        // Re-fetch (most-recently-created wins) rather than trusting the id captured before the
        // kill: on the rare occasion the grace period above still wasn't quite enough and a replay
        // genuinely re-created the approval task from scratch, this is the one DTF's own retried
        // activity actually recorded - resolving it (not the orphaned first attempt) is what
        // raises the event the orchestration is now really waiting on.
        approvalTaskId = await WaitForRealApprovalTaskAsync(runId, TimeSpan.FromSeconds(30));

        await approvalsHost.ResolveTaskAsync(approvalTaskId, decisionCode, adminUserId);

        var finalState = await dtfClient.WaitForTerminalStateAsync(runId, TimeSpan.FromSeconds(60));

        Assert.True(
            finalState.OrchestrationStatus == DurableTask.Core.OrchestrationStatus.Completed,
            $"Expected Completed but got {finalState.OrchestrationStatus}. FailureDetails={finalState.Output}\nRecent Worker log lines:\n{string.Join('\n', worker.RecentLogLines)}");

        var output = JsonSerializer.Deserialize<WorkflowRunOutput>(finalState.Output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("WorkflowRunOutput failed to deserialize.");

        Assert.Equal(expectedFinalNodeId, output.FinalNodeId);
        Assert.Equal(expectedSucceeded, output.Succeeded);

        // build-run-status-sync: after two hard kills and restarts the run's row has exactly the final
        // status the run ended with (Cancelled for the rejected path, Completed otherwise), a CompletedAt, and exactly one
        // RunOutputs row. (This proves the end state, not how many times the status statement ran: replays may re-issue it.)
        await using (var statusConnection = await SqlTestSupport.OpenConnectionAsync())
        await using (var status = statusConnection.CreateCommand())
        {
            status.CommandText =
                "SELECT r.Status, r.CompletedAt, (SELECT COUNT(*) FROM execution.RunOutputs o WHERE o.RunId = r.RunId) FROM execution.RunHistory r WHERE r.RunId = @R;";
            status.Parameters.AddWithValue("@R", runId);
            await using var statusReader = await status.ExecuteReaderAsync();
            Assert.True(await statusReader.ReadAsync());
            Assert.Equal(output.Cancelled ? "Cancelled" : "Completed", statusReader.GetString(0));
            Assert.False(statusReader.IsDBNull(1));
            Assert.Equal(1, statusReader.GetInt32(2));
        }

        if (expectedSucceeded)
        {
            // REVISION CYCLE 1: the terminal's own OutputPayloadJson on the Approved path now comes
            // from PostApprovalHttp (a real Toolkit HTTP call made AFTER the human-approval wait
            // resumed - see this file's own header), not from ApprovedDecision directly anymore -
            // ToolkitActionNodeExecutor's own OutputPayloadJson is the real HTTP response body, an
            // unpredictable string (api.github.com/zen returns a random quote), so this asserts
            // only that it is present and non-empty, never a specific value.
            Assert.False(string.IsNullOrWhiteSpace(output.OutputPayloadJson), "The Approved path's final OutputPayloadJson should carry PostApprovalHttp's own real HTTP response body forward.");
        }
        else
        {
            // The Rejected path's own terminal is still reached directly from ApprovedDecision (no
            // PostApprovalHttp node on this branch), so its OutputPayloadJson is still carried
            // forward verbatim from ApprovedDecision - {"decisionField":"...","matched":false}
            // (DecisionNodeExecutor.cs) - proving the "Approved?" decision itself evaluated the
            // real human decision correctly.
            // Since queue dispatch (step 13) an End step that ends Failed writes the queue declaration instead of carrying the previous output
            // forward: {"queueDeclared":true,"queueFailure":{...}} (TerminalNodeExecutor). The decision itself is proven by the final node id
            // assertion above (the Rejected terminal is reached only when "Approved?" evaluated the human decision as not matched).
            Assert.Contains("\"queueDeclared\":true", output.OutputPayloadJson);
            Assert.Contains("\"queueFailure\"", output.OutputPayloadJson);
        }

        // REVISION CYCLE 1 (Nebula §1, the blocking finding on this test's own proof): the
        // assertions above only prove EVENTUAL correctness - a full re-execution from scratch after
        // every kill would pass them identically. NodeExecutionActivity.ExecuteAsync logs
        // "Executing node {NodeId} of type {NodeType} (visit #{VisitCount}) for run {RunId}." on
        // every REAL invocation, and DTF never re-invokes a completed activity's body on replay
        // (see that activity's own header) - so counting these log lines across all three Worker
        // instances (WorkerProcessHandle.RecentLogLines is never cleared across a restart) is what
        // actually proves replay happened, not re-execution.
        var mergedLogs = string.Join('\n', worker.RecentLogLines);

        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node Start of type toolkit.http"));
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node Validate of type harness.turn (visit #1)"));
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node Validate of type harness.turn (visit #2)"));
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node FixTransform of type harness.turn (visit #1)"));
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node DataValidDecision of type decision (visit #1)"));
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node DataValidDecision of type decision (visit #2)"));

        var humanApprovalInvocations = CountLogOccurrences(mergedLogs, "Executing node HumanApproval of type approval.human");
        Assert.InRange(humanApprovalInvocations, 1, 2);
        Assert.Equal(1, CountLogOccurrences(mergedLogs, "Node HumanApproval finished with status Succeeded."));

        if (expectedSucceeded)
        {
            // REVISION CYCLE 1 (Nebula §4): proves PostApprovalHttp - the real, post-approval
            // Toolkit node - genuinely executed exactly once, not zero times (which would mean the
            // graph change above silently failed to wire in) and not more than once (which would
            // mean a kill after its own activity result was durably recorded still somehow
            // re-executed it, breaking replay for a node AFTER the wait specifically).
            Assert.Equal(1, CountLogOccurrences(mergedLogs, "Executing node PostApprovalHttp of type toolkit.http"));
        }
    }

    /// <summary>
    /// The Approved path: exercises every node type in the sample workflow, including both visits
    /// to Validate via the loop-back edge, the real post-approval Toolkit node, and reaches the
    /// "Completed" terminal, across two real hard-kill/restart cycles.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public Task ApprovedPath_SurvivesHardKillAndRestart_ReachesCompletedTerminal() =>
        RunReplayScenarioAsync(decisionCode: "Approved", expectedFinalNodeId: "Completed", expectedSucceeded: true, approvalsHitlPort: TestPorts.GetFree());

    /// <summary>
    /// The Rejected path: same graph, same node sequence, resolved Rejected instead - proving the
    /// OTHER terminal (and the "no" branch of the Approved? decision node) also replays correctly
    /// across the same two real hard-kill/restart cycles.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public Task RejectedPath_SurvivesHardKillAndRestart_ReachesRejectedTerminal() =>
        RunReplayScenarioAsync(decisionCode: "Rejected", expectedFinalNodeId: "Rejected", expectedSucceeded: false, approvalsHitlPort: TestPorts.GetFree());
}
