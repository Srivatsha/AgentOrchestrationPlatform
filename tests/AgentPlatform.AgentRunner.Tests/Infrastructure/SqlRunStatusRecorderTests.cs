// File: SqlRunStatusRecorderTests.cs
// Tests the REAL SqlRunStatusRecorder against the real execution.RunHistory table: the terminal guard
// (enforced in the SQL, so a late writer of any kind cannot move a finished run back), idempotence,
// first-output-wins, and a race between a final and an unfinished write.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Terminal guard and write semantics of <see cref="SqlRunStatusRecorder"/>. Runs live in the fixed Test Main tenant and are removed after each test (queue step 16).</summary>
public sealed class SqlRunStatusRecorderTests : IAsyncLifetime
{
    private readonly SqlRunStatusRecorder _recorder = new(SqlTestSupport.ConnectionString);
    private readonly SqlTestSupport.RowSet _rows = new();

    /// <summary>Nothing to prepare: the rows are made by each test and removed in <see cref="DisposeAsync"/> (xunit calls IAsyncLifetime, not IAsyncDisposable, on a test class).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the workflows and runs this test seeded.</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _rows.DisposeAsync();

    private async Task<Guid> SeedRunAsync(string status)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var tenantId = await SqlTestSupport.SeedTenantAsync(connection, "Test Main");
        var (_, ver) = await SeedWorkflowAsync(connection, tenantId, Guid.NewGuid(), "end",
            new[] { N("end", "terminal") }, Array.Empty<SqlTestSupport.GraphEdgeSeed>(), rows: _rows);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, tenantId, ver, _rows);
        await using var set = connection.CreateCommand();
        set.CommandText = "UPDATE execution.RunHistory SET Status = @S, StartedAt = NULL WHERE RunId = @R;";
        set.Parameters.AddWithValue("@S", status);
        set.Parameters.AddWithValue("@R", runId);
        await set.ExecuteNonQueryAsync();
        return runId;
    }

    private static async Task<(string Status, DateTime? CompletedAt, string? Output)> ReadAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Status, r.CompletedAt, o.OutputPayloadJson FROM execution.RunHistory r " +
            "LEFT JOIN execution.RunOutputs o ON o.RunId = r.RunId WHERE r.RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    /// <summary>Queued moves to Running and sets StartedAt; a repeat of the same write changes nothing.</summary>
    [Fact]
    public async Task Running_FromQueued_Changes_AndARepeatDoesNot()
    {
        var runId = await SeedRunAsync("Queued");

        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Running, null, default));
        Assert.False(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Running, null, default));

        Assert.Equal("Running", (await ReadAsync(runId)).Status);
    }

    /// <summary>The unfinished statuses move freely between each other.</summary>
    [Fact]
    public async Task UnfinishedStatuses_MoveBetweenEachOther()
    {
        var runId = await SeedRunAsync("Running");

        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Paused, null, default));
        Assert.Equal("Paused", (await ReadAsync(runId)).Status);
        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Running, null, default));
        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Retrying, null, default));
        Assert.Equal("Retrying", (await ReadAsync(runId)).Status);
        Assert.Null((await ReadAsync(runId)).CompletedAt);
    }

    /// <summary>A final status sets CompletedAt and the output; nothing afterwards, final or not, changes the row.</summary>
    [Theory]
    [InlineData(RecordedRunStatus.Completed)]
    [InlineData(RecordedRunStatus.Failed)]
    [InlineData(RecordedRunStatus.Cancelled)]
    public async Task FinalStatus_IsNeverOverwritten(RecordedRunStatus final)
    {
        var runId = await SeedRunAsync("Running");
        Assert.True(await _recorder.RecordAsync(runId.ToString(), final, "{\"first\":true}", default));
        var written = await ReadAsync(runId);
        Assert.Equal(final.ToString(), written.Status);
        Assert.NotNull(written.CompletedAt);

        foreach (var late in Enum.GetValues<RecordedRunStatus>())
        {
            Assert.False(await _recorder.RecordAsync(runId.ToString(), late, "{\"late\":true}", default));
        }

        var after = await ReadAsync(runId);
        Assert.Equal(final.ToString(), after.Status);
        Assert.Equal(written.CompletedAt, after.CompletedAt);
        Assert.Equal("{\"first\":true}", after.Output);
    }

    /// <summary>An id that is not a GUID, or a run with no row, is ignored without error.</summary>
    [Fact]
    public async Task UnknownOrNonRunIds_AreIgnored()
    {
        Assert.False(await _recorder.RecordAsync("not-a-guid", RecordedRunStatus.Running, null, default));
        Assert.False(await _recorder.RecordAsync(Guid.NewGuid().ToString(), RecordedRunStatus.Completed, "{}", default));
    }

    /// <summary>The retry-path writes (yieldToPaused) leave a Paused row alone; the same writes without the flag, and the resume write, move it.</summary>
    [Fact]
    public async Task YieldToPaused_RetryWrites_DoNotOverwritePaused_ButNonRetryWritesDo()
    {
        var runId = await SeedRunAsync("Paused");

        Assert.False(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Retrying, null, default, yieldToPaused: true));
        Assert.False(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Running, null, default, yieldToPaused: true));
        Assert.Equal("Paused", (await ReadAsync(runId)).Status);

        // Resume-from-event Running write: not flagged, so it does overwrite Paused.
        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Running, null, default));
        Assert.Equal("Running", (await ReadAsync(runId)).Status);

        // A flagged write over a non-Paused row still applies.
        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Retrying, null, default, yieldToPaused: true));
        Assert.Equal("Retrying", (await ReadAsync(runId)).Status);
    }

    /// <summary>A flagged final write is not blocked by Paused (only retry-path unfinished writes yield).</summary>
    [Fact]
    public async Task YieldToPaused_DoesNotBlockAFinalWrite()
    {
        var runId = await SeedRunAsync("Paused");
        Assert.True(await _recorder.RecordAsync(runId.ToString(), RecordedRunStatus.Completed, "{}", default));
        Assert.Equal("Completed", (await ReadAsync(runId)).Status);
    }

    /// <summary>The terminal literal set the SQL guards use equals the ref.RunStatusCodes rows with IsTerminal = 1.</summary>
    [Fact]
    public async Task TerminalLiteralSet_EqualsRefRunStatusCodesTerminalRows()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusCode FROM ref.RunStatusCodes WHERE IsTerminal = 1 ORDER BY StatusCode;";
        var codes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        Assert.Equal(new[] { "Cancelled", "Completed", "Failed" }, codes);
    }

    /// <summary>A late unfinished write racing the final write can never win: whichever order they land, the row ends final.</summary>
    [Fact]
    public async Task ConcurrentLateWriters_CannotMoveAFinalRunBack()
    {
        for (var round = 0; round < 10; round++)
        {
            var runId = await SeedRunAsync("Running");
            // All 17 writers are parked on one gate and released together so the race is forced, not incidental.
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task Gated(RecordedRunStatus status, string? output)
            {
                await gate.Task;
                await _recorder.RecordAsync(runId.ToString(), status, output, default);
            }

            var writes = new List<Task>();
            for (var i = 0; i < 8; i++)
            {
                var status = i % 2 == 0 ? RecordedRunStatus.Paused : RecordedRunStatus.Running;
                writes.Add(Task.Run(() => Gated(status, null)));
            }

            writes.Add(Task.Run(() => Gated(RecordedRunStatus.Completed, "{}")));
            for (var i = 0; i < 8; i++)
            {
                writes.Add(Task.Run(() => Gated(RecordedRunStatus.Retrying, null)));
            }

            await Task.Delay(50);
            gate.SetResult();
            await Task.WhenAll(writes);

            Assert.Equal("Completed", (await ReadAsync(runId)).Status);
        }
    }
}
