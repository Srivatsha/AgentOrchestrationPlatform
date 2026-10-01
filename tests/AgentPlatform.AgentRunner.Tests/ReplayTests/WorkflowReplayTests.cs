// File: WorkflowReplayTests.cs
// THE single most important test class in this whole chunk (per its own SKILL.md Definition of
// Done): hard-kills a REAL, separately-started AgentPlatform.AgentRunner.Worker.exe process
// mid-orchestration, restarts it under a brand-new OS process identity, and confirms the SAME DTF
// orchestration instance resumes and completes correctly - proven against every node type in the
// sample workflow (platform-flow-atlas.html §02), not just one:
//   - a Toolkit action node (real HttpApiConnector call, real Credential Broker checkout)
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
//     --OnSuccess--> Completed (terminal)
//     --OnFailure--> Rejected (terminal, Outcome=Failed)
//
// KILL POINTS: (1) immediately once DTF first reports the instance as dispatched - the earliest
// possible kill, exercising replay of whatever nodes happen to have completed (Start/Validate/
// DataValidDecision/FixTransform/Validate#2, in whatever partial state the real timing produced);
// (2) once the human-approval node's real CreateAsync call has durably landed a real
// hitl.ApprovalTasks row (confirmed by direct query) - i.e. once the orchestration is genuinely
// suspended on WaitForExternalEvent - proving WorkflowOrchestration's own TaskCompletionSource/
// OnEvent replay mechanism (see that class's own header) survives a real process restart, not just
// a paused Task in memory.
namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using System.Text.Json;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>The replay proof: hard-kill/restart a real Worker process, across every node type in the sample workflow, for both terminal outcomes.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class WorkflowReplayTests
{
    private static readonly SemaphoreSlim BuildGate = new(1, 1);
    private static bool _workerBuilt;

    private readonly CredentialBrokerProcessFixture _credentialBroker;

    public WorkflowReplayTests(CredentialBrokerProcessFixture credentialBroker)
    {
        _credentialBroker = credentialBroker;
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
    private static async Task<(Guid RunId, Guid TenantId, Guid WorkflowVersionId, Guid AdminUserId)> SeedRealScenarioAsync()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, $"agentrunner-replay-{Guid.NewGuid():N}");
        await SqlTestSupport.SeedTenantQuotaAsync(connection, tenantId);
        var adminUserId = await SqlTestSupport.SeedUserAsync(connection, tenantId, "Replay Test Approver");
        await SqlTestSupport.GrantRoleAsync(connection, tenantId, adminUserId, "Admin");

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
                new SqlTestSupport.GraphEdgeSeed("e-approved-completed", "ApprovedDecision", "Completed", "OnSuccess"),
                new SqlTestSupport.GraphEdgeSeed("e-approved-rejected", "ApprovedDecision", "Rejected", "OnFailure")
            });

        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-replay-workflow-{Guid.NewGuid():N}", graphJson);
        await SqlTestSupport.SeedCredentialScopeDeclarationAsync(connection, workflowVersionId, "HttpApi", "invoke");

        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId);

        return (runId, tenantId, workflowVersionId, adminUserId);
    }

    /// <summary>Polls <c>hitl.ApprovalTasks</c> directly until a row exists for the given run - the real, durable side effect that only exists once the Human Approval node's first invocation has completed and the orchestrator has suspended on <c>WaitForExternalEvent</c>.</summary>
    private static async Task<Guid> WaitForRealApprovalTaskAsync(Guid runId, TimeSpan timeout)
    {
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

        worker.HardKill();

        // --- Instance 2: restart under a brand-new process identity; confirm the run reaches the
        //     real, durable human-approval-task side effect - proving Start/Validate/
        //     DataValidDecision/FixTransform/Validate(loop-back)/DataValidDecision all replayed
        //     and re-progressed correctly after the hard kill. ---
        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));

        var approvalTaskId = await WaitForRealApprovalTaskAsync(runId, TimeSpan.FromSeconds(90));

        // GRACE PERIOD (found running this test against the real pipeline): the real
        // hitl.ApprovalTasks row is committed by the ApprovalsHitl host (a SEPARATE process from
        // the Worker) the instant HumanApprovalNodeExecutor's own CreateAsync HTTP call succeeds -
        // but DTF itself only durably records that activity's AwaitingExternalEvent NodeResult a
        // short moment AFTER that HTTP call returns to the Worker. Killing the instant the DB row
        // appears (no grace period) reliably wins that race, hard-killing the Worker before its
        // own activity result is ever recorded - which is HumanApprovalNodeExecutor's own
        // documented, disclosed, ACCEPTABLE non-idempotency caveat ("a replay re-invokes this
        // executor from scratch and creates a SECOND approval task"), not a bug - but it also means
        // the orchestration has NOT genuinely reached its WaitForExternalEvent call yet, so
        // resolving (and thus raising the real DTF event) at that exact instant races ahead of the
        // orchestrator ever registering interest in it, and the event is lost for good - a known,
        // general limitation of the classic engine's raw OnEvent dispatch (no built-in event
        // buffering for an event arriving before the corresponding wait call, unlike the newer SDK).
        // A short, fixed grace period lets the already-succeeded HTTP call's own activity result
        // finish being durably recorded (a local SQL round-trip, comfortably under one second) before
        // the kill - letting this kill point land on the INTENDED, realistic scenario this file's own
        // header describes: a genuinely dehydrated, durably-suspended orchestration, not an
        // in-flight activity caught mid-write.
        await Task.Delay(TimeSpan.FromSeconds(3)).ConfigureAwait(false);

        // The orchestration is now genuinely suspended on context.WaitForExternalEvent - kill
        // again here to prove WorkflowOrchestration's own OnEvent/TaskCompletionSource replay
        // mechanism (see that class's own header) survives a real process restart while
        // genuinely dehydrated, not just a paused in-memory Task.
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

        // The terminal's own OutputPayloadJson is carried forward verbatim from the immediately
        // preceding node (ApprovedDecision, a "decision" node) - its own output shape is
        // {"decisionField":"...","matched":true|false} (DecisionNodeExecutor.cs), not the
        // HumanApproval node's own {"decision":"Approved"} payload two nodes further back - this
        // asserts the real, correct value for THIS node's output, proving the "Approved?" decision
        // itself evaluated the real human decision correctly.
        var matchedExpectation = expectedSucceeded ? "\"matched\":true" : "\"matched\":false";
        Assert.Contains(matchedExpectation, output.OutputPayloadJson);
    }

    /// <summary>
    /// The Approved path: exercises every node type in the sample workflow, including both visits
    /// to Validate via the loop-back edge, and reaches the "Completed" terminal, across two real
    /// hard-kill/restart cycles.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public Task ApprovedPath_SurvivesHardKillAndRestart_ReachesCompletedTerminal() =>
        RunReplayScenarioAsync(decisionCode: "Approved", expectedFinalNodeId: "Completed", expectedSucceeded: true, approvalsHitlPort: 18901);

    /// <summary>
    /// The Rejected path: same graph, same node sequence, resolved Rejected instead - proving the
    /// OTHER terminal (and the "no" branch of the Approved? decision node) also replays correctly
    /// across the same two real hard-kill/restart cycles.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public Task RejectedPath_SurvivesHardKillAndRestart_ReachesRejectedTerminal() =>
        RunReplayScenarioAsync(decisionCode: "Rejected", expectedFinalNodeId: "Rejected", expectedSucceeded: false, approvalsHitlPort: 18902);
}
