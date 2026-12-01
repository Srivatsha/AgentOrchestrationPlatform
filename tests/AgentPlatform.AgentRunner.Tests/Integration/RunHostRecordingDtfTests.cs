// File: RunHostRecordingDtfTests.cs
// Proves build-run-origin recording against the real thing: the REAL WorkflowOrchestration, REAL LoadGraph / NodeExecution /
// RecordRunHost activities and the REAL SqlRunHostRecorder over a real SQL-backed task hub, writing execution.RunExecutionHosts in the
// test database. The orchestration replays its whole history every time an event or timer wakes it, so a Resume row written after the
// approval event or timer also proves the Start command replays to the same sequence number. The only doubles are the leaf test
// executors and the approvals port the real approval executor calls. Runs live in the fixed Test Main tenant.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Microsoft.Data.SqlClient;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Run-host rows written at run start and after each wait resumes.</summary>
public sealed class RunHostRecordingDtfTests : IClassFixture<CancellationHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(90);

    private readonly CancellationHostFixture _fx;

    /// <summary>Receives the shared host (approvals port wired).</summary>
    public RunHostRecordingDtfTests(CancellationHostFixture fixture) => _fx = fixture;

    private async Task<(Guid RunId, Guid VersionId)> SeedRunAsync(
        string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, ver) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), start, nodes, edges, rows: _fx.Rows);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, _fx.TenantId, ver, _fx.Rows);
        return (runId, ver);
    }

    private static async Task<List<(int Sequence, string Reason, string? WaitKind, string RunnerId, string Machine, string RunAs)>> ReadHostsAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Sequence, Reason, WaitKind, RunnerId, MachineName, RunAsAccount FROM execution.RunExecutionHosts WHERE RunId = @R ORDER BY Sequence;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(int, string, string?, string, string, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        }

        return rows;
    }

    private static async Task WaitForStatusAsync(Guid runId, string status)
    {
        var deadline = DateTime.UtcNow + LoadedMachine.Bound(TimeSpan.FromSeconds(45));
        while (true)
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Status FROM execution.RunHistory WHERE RunId = @R;";
            command.Parameters.AddWithValue("@R", runId);
            if ((string?)await command.ExecuteScalarAsync() == status)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Run {runId} never showed {status}.");
            }

            await Task.Delay(100);
        }
    }

    /// <summary>A flagged run with no wait records exactly one Start row carrying this Runner's identity.</summary>
    [Fact]
    public async Task FlaggedRun_RecordsOneStartRow_WithTheRunnerIdentity()
    {
        var (runId, ver) = await SeedRunAsync("a", new[] { N("a", "test.echo"), N("end", "terminal") }, new[] { E("a", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", recordsRunHost: true);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var rows = await ReadHostsAsync(runId);
        var row = Assert.Single(rows);
        Assert.Equal((1, "Start", (string?)null), (row.Sequence, row.Reason, row.WaitKind));
        Assert.Equal(InProcessDtfHost.TestIdentity.RunnerId, row.RunnerId);
        Assert.Equal(InProcessDtfHost.TestIdentity.MachineName, row.Machine);
        Assert.Equal(InProcessDtfHost.TestIdentity.RunAsAccount, row.RunAs);
    }

    /// <summary>After an approval wait the run records a Resume row (sequence 2, Approval); the Start row is not repeated by the replays the wait causes.</summary>
    [Fact]
    public async Task ApprovalWait_RecordsStart_ThenResumeAfterApproval()
    {
        var (runId, ver) = await SeedRunAsync("gate",
            new[] { N("gate", "approval.human", ("AssigneeRule", "role:Approver"), ("SlaWindowMinutes", "60")), N("end", "terminal") },
            new[] { E("gate", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", recordsRunHost: true);
        await WaitForStatusAsync(runId, "Paused");
        Assert.Equal(new[] { (1, "Start") }, (await ReadHostsAsync(runId)).Select(r => (r.Sequence, r.Reason)));

        await _fx.Host.RaiseApprovalResolvedAsync(runId, "Approved");
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var rows = await ReadHostsAsync(runId);
        Assert.Equal(new[] { (1, "Start", (string?)null), (2, "Resume", "Approval") }, rows.Select(r => (r.Sequence, r.Reason, r.WaitKind)));
    }

    /// <summary>A wait.timer node records a Resume row (Timer) once the timer fires.</summary>
    [Fact]
    public async Task TimerWait_RecordsResumeAfterTimer()
    {
        var (runId, ver) = await SeedRunAsync("w",
            new[] { N("w", "wait.timer", ("Duration", "1")), N("end", "terminal") }, new[] { E("w", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", recordsRunHost: true);
        await _fx.Host.WaitAsync(runId, RunTimeout);

        var rows = await ReadHostsAsync(runId);
        Assert.Equal(new[] { (1, "Start", (string?)null), (2, "Resume", "Timer") }, rows.Select(r => (r.Sequence, r.Reason, r.WaitKind)));
    }

    /// <summary>A run started without the flag (as one in flight before this build) writes nothing and still completes: its history is unchanged.</summary>
    [Fact]
    public async Task FlagOff_WritesNothing_AndTheRunStillCompletes()
    {
        var (runId, ver) = await SeedRunAsync("w",
            new[] { N("w", "wait.timer", ("Duration", "1")), N("end", "terminal") }, new[] { E("w", "end") });

        await _fx.Host.StartAsync(runId, ver, "{}", recordsRunHost: false);
        var outcome = await _fx.Host.WaitAsync(runId, RunTimeout);

        Assert.True(outcome.Output!.Succeeded);
        Assert.Empty(await ReadHostsAsync(runId));
    }

    /// <summary>The real recorder is idempotent per (run, sequence): a repeated call (a retried or replayed activity) inserts nothing and keeps the first row.</summary>
    [Fact]
    public async Task SqlRunHostRecorder_IsIdempotentPerRunAndSequence()
    {
        var (runId, _) = await SeedRunAsync("a", new[] { N("a", "test.echo"), N("end", "terminal") }, new[] { E("a", "end") });
        var recorder = new SqlRunHostRecorder(SqlTestSupport.ConnectionString);
        var first = new AgentPlatform.AgentRunner.Application.Models.RunnerIdentity("runner-one", "BOX1", "D\\one");
        var second = new AgentPlatform.AgentRunner.Application.Models.RunnerIdentity("runner-two", "BOX2", "D\\two");

        Assert.True(await recorder.RecordAsync(_fx.TenantId, runId, 1, "Start", null, first, CancellationToken.None));
        Assert.False(await recorder.RecordAsync(_fx.TenantId, runId, 1, "Start", null, second, CancellationToken.None));
        Assert.True(await recorder.RecordAsync(_fx.TenantId, runId, 2, "Resume", "Approval", second, CancellationToken.None));

        var rows = await ReadHostsAsync(runId);
        Assert.Equal(new[] { "runner-one", "runner-two" }, rows.Select(r => r.RunnerId));
    }

    /// <summary>The table refuses a Resume with no wait kind and a Start with one, so a bad write cannot be stored.</summary>
    [Fact]
    public async Task Table_RefusesInconsistentReasonAndWaitKind()
    {
        var (runId, _) = await SeedRunAsync("a", new[] { N("a", "test.echo"), N("end", "terminal") }, new[] { E("a", "end") });
        var recorder = new SqlRunHostRecorder(SqlTestSupport.ConnectionString);
        var identity = InProcessDtfHost.TestIdentity;

        await Assert.ThrowsAsync<SqlException>(() => recorder.RecordAsync(_fx.TenantId, runId, 1, "Resume", null, identity, CancellationToken.None));
        await Assert.ThrowsAsync<SqlException>(() => recorder.RecordAsync(_fx.TenantId, runId, 1, "Start", "Timer", identity, CancellationToken.None));
    }
}
