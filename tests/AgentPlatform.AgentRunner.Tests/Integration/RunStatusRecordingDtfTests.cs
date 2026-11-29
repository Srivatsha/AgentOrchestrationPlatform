// File: RunStatusRecordingDtfTests.cs
// Proves build-run-status-sync against the real thing: the REAL WorkflowOrchestration, REAL
// LoadGraph / NodeExecution / RecordRunEnd activities and the REAL SqlRunStatusRecorder, over a real
// SQL-backed task hub in a private schema, writing to the real execution.RunHistory table. Nothing
// here reads the run through the Gateway: the point is that the table is right with nobody looking.
// The only doubles are the leaf test executors and the approvals port the real approval executor calls.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Tests.TestSupport;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Run status recorded by the Runner as a run progresses, with no reader involved.</summary>
public sealed class RunStatusRecordingDtfTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host (approvals port wired).</summary>
    public RunStatusRecordingDtfTests(CancellationHostFixture fixture) => _fx = fixture;

    /// <summary>Seeds a promoted workflow and a Queued run row for it, as the Gateway leaves it at dispatch.</summary>
    private async Task<(Guid RunId, Guid VersionId)> SeedQueuedRunAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, ver, _fx.Rows);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        return (runId, ver);
    }

    private static async Task<(string Status, DateTime? StartedAt, DateTime? CompletedAt, int Outputs)> ReadRowAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Status, r.StartedAt, r.CompletedAt, (SELECT COUNT(*) FROM execution.RunOutputs o WHERE o.RunId = r.RunId) " +
            "FROM execution.RunHistory r WHERE r.RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetDateTime(2), reader.GetInt32(3));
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

    /// <summary>A run nobody reads reaches Completed, with a CompletedAt and exactly one recorded output.</summary>
    [Fact]
    public async Task RunNobodyReads_ReachesCompleted_WithOutputAndTimestamps()
    {
        var (runId, ver) = await SeedQueuedRunAsync("a",
            new[] { N("a", "test.echo"), N("end", "terminal") }, new[] { E("a", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var row = await ReadRowAsync(runId);
        Assert.Equal("Completed", row.Status);
        Assert.NotNull(row.StartedAt);
        Assert.NotNull(row.CompletedAt);
        Assert.Equal(1, row.Outputs);
    }

    /// <summary>A run that ends on a failing terminal node reads Completed (output Succeeded=false), exactly as the Gateway's read of the engine does.</summary>
    [Fact]
    public async Task RunEndingOnAFailureTerminal_IsRecordedLikeTheGatewayReadsIt()
    {
        var (runId, ver) = await SeedQueuedRunAsync("bad",
            new[] { N("bad", "terminal", ("Outcome", "Failed")) }, Array.Empty<SqlTestSupport.GraphEdgeSeed>());

        await _fx.Host.StartAsync(runId, ver, "{}");
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.False(outcome.Output!.Succeeded);
        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A run that faults (an unhandled exception in a node) is recorded Failed, and the engine still marks the instance Failed.</summary>
    [Fact]
    public async Task RunThatFaults_IsRecordedFailed()
    {
        var (runId, ver) = await SeedQueuedRunAsync("boom",
            new[] { N("boom", "test.throw"), N("end", "terminal") }, new[] { E("boom", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => _fx.Host.WaitAsync(runId, RunTimeout));

        var row = await ReadRowAsync(runId);
        Assert.Equal("Failed", row.Status);
        Assert.NotNull(row.CompletedAt);
    }

    /// <summary>A cancelled run is recorded Cancelled.</summary>
    [Fact]
    public async Task CancelledRun_IsRecordedCancelled()
    {
        var (runId, ver) = await SeedQueuedRunAsync("slow",
            new[] { N("slow", "test.slow", ("SleepSeconds", "3")), N("next", "test.echo"), N("end", "terminal") },
            new[] { E("slow", "next"), E("next", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitForStatusAsync(runId, "Running");
        await _fx.Host.RaiseCancelAsync(runId);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>A rejected approval ends the run Cancelled (spec section 23 default) and the row says so.</summary>
    [Fact]
    public async Task RejectedApproval_IsRecordedCancelled()
    {
        var (runId, ver) = await SeedQueuedRunAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("end", "terminal", ("Outcome", "Failed")),
            },
            new[] { E("gate", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitForStatusAsync(runId, "Paused");
        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Rejected");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.Equal("Cancelled", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>Paused while waiting on an approval, Running again once it is decided, then Completed.</summary>
    [Fact]
    public async Task ApprovalWait_ShowsPaused_ThenRunning_ThenCompleted()
    {
        var (runId, ver) = await SeedQueuedRunAsync("gate",
            new[]
            {
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("slow", "test.slow", ("SleepSeconds", "4")),
                N("end", "terminal"),
            },
            new[] { E("gate", "slow"), E("slow", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitForStatusAsync(runId, "Paused");
        await Task.Delay(1500);
        Assert.Equal("Paused", (await ReadRowAsync(runId)).Status);

        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Approved");
        await WaitForStatusAsync(runId, "Running");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>Retrying while a failed attempt waits to be tried again, Running on the next attempt, then Completed.</summary>
    [Fact]
    public async Task RetryBackoff_ShowsRetrying_ThenRunning_ThenCompleted()
    {
        var (runId, ver) = await SeedQueuedRunAsync("flaky",
            new[]
            {
                N("flaky", "test.flaky", ("FailTimes", "1"), ("MaxAttempts", "3"), ("BackoffSeconds", "5")),
                N("slow", "test.slow", ("SleepSeconds", "4")),
                N("end", "terminal"),
            },
            new[] { E("flaky", "slow", "OnSuccess"), E("slow", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitForStatusAsync(runId, "Retrying");
        await WaitForStatusAsync(runId, "Running");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>
    /// Parallel branches: branch A waits on an approval (Paused), branch B fails once, backs off (Retrying) and runs
    /// attempt 2 (Running). The retry-path writes must not overwrite the Paused row while A still waits.
    /// </summary>
    [Fact]
    public async Task Fork_OneBranchPaused_OtherBranchRetriesThenRuns_RowStaysPaused()
    {
        var (runId, ver) = await SeedQueuedRunAsync("fork",
            new[]
            {
                N("fork", "parallel.fork"),
                N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")),
                N("flaky", "test.flaky", ("FailTimes", "1"), ("MaxAttempts", "3"), ("BackoffSeconds", "2")),
                N("join", "parallel.join"),
                N("end", "terminal"),
            },
            new[] { E("fork", "gate"), E("fork", "flaky"), E("gate", "join"), E("flaky", "join"), E("join", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}");
        await WaitForStatusAsync(runId, "Paused");

        // Long enough for B to fail, back off 2s and start and finish attempt 2.
        var until = DateTime.UtcNow.AddSeconds(7);
        while (DateTime.UtcNow < until)
        {
            Assert.Equal("Paused", (await ReadRowAsync(runId)).Status);
            await Task.Delay(150);
        }

        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Approved");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.Equal("Completed", (await ReadRowAsync(runId)).Status);
    }

    /// <summary>
    /// A run started before final statuses were recorded (its input has no RunStatusAware flag) issues none of the
    /// new commands, so it keeps replaying; its row is left for the read path and the repair tool.
    /// </summary>
    [Fact]
    public async Task RunWithoutTheFlag_IssuesNoEndCommand_AndLeavesTheRowToTheReadPath()
    {
        var (runId, ver) = await SeedQueuedRunAsync("a",
            new[] { N("a", "test.echo"), N("end", "terminal") }, new[] { E("a", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", runStatusAware: false);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var row = await ReadRowAsync(runId);
        Assert.Equal("Running", row.Status);
        Assert.Null(row.CompletedAt);
    }
}
