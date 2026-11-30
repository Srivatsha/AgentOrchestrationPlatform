// File: CancelRestartReplayTests.cs
// Proves, across a REAL process boundary, that a cancel request survives a Worker crash: a run paused on an
// approval is cancelled while the Worker is dead, or while the cancel cleanup is mid-flight, and a Worker
// restarted under a new OS process still ends the run Cancelled with the cleanup done exactly once.
//
// Real DTF (a private SQL schema per test), a real separately-started Worker.exe hard-killed with
// WorkerProcessHandle.HardKill, a real Approvals API host (ApprovalsHitlTestHost) over the real database.
// No in-process orchestration host is used. The only manipulation is in the Approvals test host, which can
// hold the FIRST cancel-for-run request open until the Worker that sent it is killed, so that "killed while the
// cleanup activity is mid-call" is deterministic rather than a timing guess.
//
// Case (a): paused on the approval -> Worker hard-killed -> RunCancelRequested raised while no Worker is
//           alive -> Worker restarted.
// Case (b): paused on the approval -> RunCancelRequested raised to a live Worker, which consumes it and starts
//           the cleanup activity -> Worker hard-killed while that activity's HTTP call is in flight, before it
//           completed -> Worker restarted.
// Both assert: the run's output is Cancelled with reason CancellationRequested (the cancel event itself is named RunCancelRequested); exactly one cleanup completion is
// logged across all Worker lifetimes and exactly one cancel-for-run call was executed by the Approvals API; the
// pending approval task row is Cancelled.

namespace AgentPlatform.AgentRunner.Tests.ReplayTests;

using System.Text.Json;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Xunit;

/// <summary>Restart-during-cancel proofs under real DTF and a real Worker process.</summary>
[Collection(CredentialBrokerCollection.Name)]
public sealed class CancelRestartReplayTests : IAsyncLifetime
{
    private readonly CredentialBrokerProcessFixture _credentialBroker;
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

    /// <summary>Creates the test class with the collection-shared Credential Broker (the Worker needs an address for it; this graph never uses it).</summary>
    public CancelRestartReplayTests(CredentialBrokerProcessFixture credentialBroker) => _credentialBroker = credentialBroker;

    private async Task<(Guid RunId, Guid TenantId, Guid WorkflowVersionId)> SeedAsync()
    {
        _rows = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestIsolation);
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = FixedTestData.TestIsolation;
        await SqlTestSupport.SeedTenantQuotaAsync(connection, tenantId);

        var graphJson = SqlTestSupport.BuildGraphDocumentJson(
            "HumanApproval",
            new[]
            {
                new SqlTestSupport.GraphNodeSeed("HumanApproval", "approval.human", new Dictionary<string, string>
                {
                    ["AssigneeRule"] = "role:Approver",
                    ["SlaWindowMinutes"] = "60",
                }),
                new SqlTestSupport.GraphNodeSeed("Completed", "terminal", new Dictionary<string, string>()),
            },
            new[] { new SqlTestSupport.GraphEdgeSeed("e-approval-completed", "HumanApproval", "Completed", "Always") });

        var workflowVersionId = await SqlTestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"agentrunner-cancelrestart-workflow-{Guid.NewGuid():N}", graphJson, _rows);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId, _rows);
        return (runId, tenantId, workflowVersionId);
    }

    /// <summary>
    /// Polls until the run has an approval task row, and returns it; fails with the Approvals and Worker diagnostics when none appears in time.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Compute the deadline.
    /// 2. Every 500 ms read the task row for the run and return it once present.
    /// 3. On timeout throw with the captured Approvals warnings and Worker log lines to explain why.
    /// </remarks>
    private static async Task<(Guid TaskId, string Status)> WaitForPendingTaskAsync(Guid runId, TimeSpan timeout, WorkerProcessHandle? worker = null, ApprovalsHitlTestHost? approvals = null)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var row = await ReadTaskAsync(runId);
            if (row is not null)
            {
                return row.Value;
            }

            await Task.Delay(500).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"No hitl.ApprovalTasks row appeared for run {runId} within {timeout}. Approvals warnings: {(approvals is null ? "n/a" : string.Join(" | ", approvals.Warnings))}. Worker log: {(worker is null ? "n/a" : string.Join(" | ", worker.RecentLogLines))}");
    }

    private static async Task<(Guid TaskId, string Status)?> ReadTaskAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 1 ApprovalTaskId, Status FROM hitl.ApprovalTasks WHERE RunId = @RunId ORDER BY CreatedAt DESC;";
        command.Parameters.AddWithValue("@RunId", runId);
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetGuid(0), reader.GetString(1)) : null;
    }

    private static int CountCleanupCompletions(IEnumerable<string> logLines, Guid runId) =>
        logLines.Count(l => l.Contains($"Cleanup of cancelled run {runId}: closed", StringComparison.Ordinal));

    /// <summary>Waits for the log of any Worker instance to show the orchestration consumed the cancel.</summary>
    private static async Task WaitForLogAsync(WorkerProcessHandle worker, string fragment, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (worker.RecentLogLines.Any(l => l.Contains(fragment, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(200).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"Worker log never showed '{fragment}'. Log:\n{string.Join('\n', worker.RecentLogLines)}");
    }

    private static void AssertCancelledOutput(DurableTask.Core.OrchestrationState finalState, WorkerProcessHandle worker)
    {
        Assert.True(
            finalState.OrchestrationStatus == DurableTask.Core.OrchestrationStatus.Completed,
            $"Expected Completed but got {finalState.OrchestrationStatus}: {finalState.Output}\n{string.Join('\n', worker.RecentLogLines)}");
        var output = JsonSerializer.Deserialize<WorkflowRunOutput>(finalState.Output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.True(output.Cancelled, $"The run did not end Cancelled. Output: {finalState.Output}\n{string.Join('\n', worker.RecentLogLines)}");
        // The reason is RunEndClassifier.CancellationRequested; "RunCancelRequested" is the name of the EVENT that triggers it.
        Assert.Equal(RunEndClassifier.CancellationRequested, output.CancelReason);
        Assert.Equal("CancellationRequested", output.CancelReason);
        Assert.False(output.Succeeded);
    }

    /// <summary>
    /// Case (a): the cancel is raised while NO Worker is alive. After a restart under a new process, the replayed
    /// orchestration consumes the buffered cancel, runs the cleanup once and ends Cancelled.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public async Task CancelRaisedWhileWorkerIsDead_RestartedWorkerEndsRunCancelled_CleanupOnce_TaskClosed()
    {
        // The test project references the Worker, so it is already built into its output; no nested dotnet build here.
        var (runId, tenantId, workflowVersionId) = await SeedAsync();
        var taskHubName = $"agentrunner-cancela-{Guid.NewGuid():N}";

        await using var approvals = await ApprovalsHitlTestHost.StartAsync(TestPorts.GetFree(), tenantId, taskHubName);
        var dtf = new DtfTestClient(taskHubName);
        await using var worker = new WorkerProcessHandle(taskHubName, _credentialBroker.BaseAddress, approvals.BaseAddress, workItemLockTimeoutSeconds: 10);

        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        await dtf.DispatchAsync(runId, workflowVersionId, "{}", cancellationAware: true);

        // Paused on the approval: the real task row exists and the orchestration is waiting for the event.
        var (taskId, statusBefore) = await WaitForPendingTaskAsync(runId, TimeSpan.FromSeconds(90), worker, approvals);
        Assert.Equal("Pending", statusBefore);
        await WaitForLogAsync(worker, "Node HumanApproval finished with status", TimeSpan.FromSeconds(30));
        await dtf.WaitUntilParkedAsync(runId, TimeSpan.FromSeconds(60)); // the completion is durably committed, so no redelivery after the kill

        worker.HardKill();
        await dtf.RaiseCancelAsync(runId); // nobody is alive to receive it

        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        var finalState = await dtf.WaitForTerminalStateAsync(runId, TimeSpan.FromSeconds(90));

        AssertCancelledOutput(finalState, worker);
        Assert.Equal(1, CountCleanupCompletions(worker.RecentLogLines, runId));
        Assert.Equal(1, approvals.CancelForRunServed);
        var after = await ReadTaskAsync(runId);
        Assert.Equal(taskId, after!.Value.TaskId);
        Assert.Equal("Cancelled", after.Value.Status);
        Assert.Equal(1, worker.RecentLogLines.Count(l => l.Contains("Executing node HumanApproval", StringComparison.Ordinal)));
    }

    /// <summary>
    /// Case (b): the cancel reaches a live Worker, which starts the cleanup activity; the Worker is killed while that
    /// activity's call to the Approvals API is in flight and has not completed. The restarted Worker must redo the
    /// cleanup, once, and end the run Cancelled.
    /// </summary>
    [Fact]
    [Trait("Category", "Replay")]
    public async Task WorkerKilledAfterCancelConsumedBeforeCleanupCompletes_RestartEndsRunCancelled_CleanupOnce_TaskClosed()
    {
        // The test project references the Worker, so it is already built into its output; no nested dotnet build here.
        var (runId, tenantId, workflowVersionId) = await SeedAsync();
        var taskHubName = $"agentrunner-cancelb-{Guid.NewGuid():N}";

        await using var approvals = await ApprovalsHitlTestHost.StartAsync(TestPorts.GetFree(), tenantId, taskHubName);
        approvals.HoldFirstCancelForRun = true;
        var dtf = new DtfTestClient(taskHubName);
        await using var worker = new WorkerProcessHandle(taskHubName, _credentialBroker.BaseAddress, approvals.BaseAddress, workItemLockTimeoutSeconds: 10);

        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        await dtf.DispatchAsync(runId, workflowVersionId, "{}", cancellationAware: true);

        var (taskId, statusBefore) = await WaitForPendingTaskAsync(runId, TimeSpan.FromSeconds(90), worker, approvals);
        Assert.Equal("Pending", statusBefore);
        await WaitForLogAsync(worker, "Node HumanApproval finished with status", TimeSpan.FromSeconds(30));
        await dtf.WaitUntilParkedAsync(runId, TimeSpan.FromSeconds(60));

        await dtf.RaiseCancelAsync(runId);

        // The cancel has been consumed and the cleanup activity is mid-call: its request reached the Approvals API
        // and is being held. Kill now - the activity has not completed and nothing was closed.
        await approvals.CancelForRunArrived.Task.WaitAsync(TimeSpan.FromSeconds(60));
        worker.HardKill();
        Assert.Equal(0, CountCleanupCompletions(worker.RecentLogLines, runId));
        Assert.Equal("Pending", (await ReadTaskAsync(runId))!.Value.Status);

        await worker.StartAsync();
        await worker.WaitUntilReadyAsync(TimeSpan.FromSeconds(30));
        var finalState = await dtf.WaitForTerminalStateAsync(runId, TimeSpan.FromSeconds(120));

        AssertCancelledOutput(finalState, worker);
        Assert.Equal(1, CountCleanupCompletions(worker.RecentLogLines, runId));
        Assert.Equal(1, approvals.CancelForRunServed);
        var after = await ReadTaskAsync(runId);
        Assert.Equal(taskId, after!.Value.TaskId);
        Assert.Equal("Cancelled", after.Value.Status);
    }
}
