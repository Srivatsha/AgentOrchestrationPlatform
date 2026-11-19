// File: PurgeCoalesceSinkTests.cs
// Real-SQL tests of the governed purge, the coalescing writer and the buffered background sink.
//   Purge: rows older than the retention leave from the OLD END only; the AuditPurged event is written in the same transaction with the count, the from/to
//          times and the anchor hash; the verifier passes starting from the anchor; a cutoff younger than 30 days is refused by the procedure itself; only
//          the purge role can run the procedure (the application role cannot); retention below the floor is refused by the options; the hosted service
//          runs the job.
//   Coalescing: a flood from one source in one window is ONE row plus one summary row carrying the suppressed count; another source is separate.
//   Background sink: events queued while the database is unreachable are written after it comes up; a full buffer drops the oldest and counts it.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.Audit.Tests;

/// <summary>Purge, coalescing and buffering.</summary>
public sealed class PurgeCoalesceSinkTests
{
    private static async Task SeedAgedAsync(AuditHarness h, int old, int recent)
    {
        for (var i = 0; i < old; i++)
        {
            await h.AppendAsync("old" + i, DateTimeOffset.UtcNow.AddDays(-500).AddMinutes(i));
        }

        for (var i = 0; i < recent; i++)
        {
            await h.AppendAsync("recent" + i, DateTimeOffset.UtcNow.AddDays(-1));
        }
    }

    /// <summary>The purge removes only old rows from the old end, writes its own event in the same transaction, and the chain verifies from the anchor.</summary>
    [Fact]
    public async Task Purge_RemovesOldEnd_WritesItsOwnEvent_AndVerifiesFromTheAnchor()
    {
        using var h = AuditHarness.Create();
        await SeedAgedAsync(h, old: 4, recent: 3);
        var before = await h.RowsAsync();
        var lastOld = before[3];

        var result = await h.Purge.RunAsync();

        Assert.Equal(4, result.RowsPurged);
        Assert.Equal(4, result.AnchorSequence);
        Assert.Equal(Convert.ToHexString(lastOld.Hash).ToLowerInvariant(), result.AnchorHash);
        var rows = await h.RowsAsync();
        Assert.Equal(new long[] { 5, 6, 7, 8 }, rows.Select(r => r.Sequence).ToArray());
        var purged = rows[^1];
        Assert.Equal((AuditEventTypes.AuditCategory, AuditEventTypes.AuditPurged, "Granted"), (purged.Category, purged.EventType, purged.Outcome));
        Assert.Contains("\"purgedCount\":4", purged.AttributesJson, StringComparison.Ordinal);
        Assert.Contains($"\"anchorHash\":\"{result.AnchorHash}\"", purged.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"anchorSequence\":4", purged.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"retentionDays\":400", purged.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"fromUtc\":\"", purged.AttributesJson, StringComparison.Ordinal);

        var verified = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.True(verified.Ok);
        Assert.Equal(4, verified.RowsChecked);

        // The chain continues after the purge, and a second run with nothing old is a no-op that writes no event.
        await h.AppendAsync("after");
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
        var count = (await h.RowsAsync()).Count;
        Assert.Equal(0, (await h.Purge.RunAsync()).RowsPurged);
        Assert.Equal(count, (await h.RowsAsync()).Count);
    }

    /// <summary>After a purge, tampering with a remaining row is still found, and a row after the anchor that does not follow it is an anchor break.</summary>
    [Fact]
    public async Task AfterAPurge_TamperingIsStillDetected()
    {
        using var h = AuditHarness.Create();
        await SeedAgedAsync(h, old: 3, recent: 3);
        await h.Purge.RunAsync();
        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET Outcome = N'Error' WHERE ChainId = @c AND Sequence = 5");
        var tampered = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.Equal((5L, AuditBreak.HashMismatch), (tampered.FirstBrokenSequence, tampered.Break));

        await h.PrivilegedAsync("UPDATE audit.AuditEvents SET Outcome = N'Granted' WHERE ChainId = @c AND Sequence = 5");
        await h.PrivilegedAsync("UPDATE audit.AuditPurgeAnchors SET PurgedThroughHash = 0x01 WHERE ChainId = @c");
        var anchor = await h.Verifier.VerifyAsync(new AuditVerifyRange());
        Assert.Equal(AuditBreak.AnchorMismatch, anchor.Break);
    }

    /// <summary>A purge keeps the newest row even when every row is old, so the chain never loses its head.</summary>
    [Fact]
    public async Task Purge_NeverRemovesTheNewestRow()
    {
        using var h = AuditHarness.Create();
        await SeedAgedAsync(h, old: 3, recent: 0);
        var result = await h.Purge.RunAsync();
        Assert.Equal(2, result.RowsPurged);
        Assert.Equal(new long[] { 3, 4 }, (await h.RowsAsync()).Select(r => r.Sequence).ToArray());
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
    }

    /// <summary>The procedure refuses a cutoff younger than 30 days whatever the caller passes, and only the purge role may run it.</summary>
    [Fact]
    public async Task Procedure_EnforcesTheFloor_AndIsRestrictedToThePurgeRole()
    {
        using var h = AuditHarness.Create();
        await SeedAgedAsync(h, old: 2, recent: 1);

        async Task<int?> CallAs(string user, DateTime cutoff)
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString());
            await connection.OpenAsync();
            await using var command = new SqlCommand(
                $"BEGIN TRAN; EXECUTE AS USER = '{user}'; DECLARE @r BIGINT, @f DATETIME2, @t DATETIME2, @s BIGINT, @h BINARY(32); EXEC audit.PurgeOldEvents @c, @cutoff, @r OUTPUT, @f OUTPUT, @t OUTPUT, @s OUTPUT, @h OUTPUT; REVERT; ROLLBACK;",
                connection);
            command.Parameters.AddWithValue("@c", h.ChainId);
            command.Parameters.Add(new SqlParameter("@cutoff", System.Data.SqlDbType.DateTime2) { Value = cutoff });
            try
            {
                await command.ExecuteNonQueryAsync();
                return null;
            }
            catch (SqlException ex)
            {
                await using var cleanup = new SqlCommand("REVERT; IF @@TRANCOUNT > 0 ROLLBACK;", connection);
                await cleanup.ExecuteNonQueryAsync();
                return ex.Number;
            }
        }

        Assert.Equal(50011, await CallAs("audit_purge_user", DateTime.UtcNow.AddDays(-5)));
        Assert.Equal(229, await CallAs("app_user", DateTime.UtcNow.AddDays(-400)));
        Assert.Null(await CallAs("audit_purge_user", DateTime.UtcNow.AddDays(-400)));
        Assert.Equal(3, (await h.RowsAsync()).Count);
    }

    /// <summary>A retention below the 30-day floor is refused by the settings.</summary>
    [Fact]
    public void RetentionBelowTheFloor_IsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => AuditHarness.Create(o => o.RetentionDays = 29));
        Assert.Equal(400, new AuditOptions().RetentionDays);
        AuditHarness.Create(o => o.RetentionDays = 30).Dispose();
    }

    /// <summary>The hosted purge service runs the job and removes old rows.</summary>
    [Fact]
    public async Task HostedPurgeService_RunsTheJob()
    {
        using var h = AuditHarness.Create(o => o.PurgeEnabled = true);
        await SeedAgedAsync(h, old: 3, recent: 1);
        using var service = new AuditPurgeHostedService(h.Purge, h.Options, NullLogger<AuditPurgeHostedService>.Instance);
        await service.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && (await h.RowsAsync()).Any(r => r.EventType == TestEventTypes.Main && r.Sequence <= 2))
        {
            await Task.Delay(100);
        }

        await service.StopAsync(CancellationToken.None);
        var rows = await h.RowsAsync();
        Assert.DoesNotContain(rows, r => r.Sequence <= 2);
        Assert.Contains(rows, r => r.EventType == AuditEventTypes.AuditPurged);
    }

    /// <summary>A flood from one source in one window is one row plus one summary row with the suppressed count; another source is separate.</summary>
    [Fact]
    public async Task Coalescing_WritesOneRowPerKeyAndWindow_PlusASummary()
    {
        using var h = AuditHarness.Create(o => o.CoalesceWindowSeconds = 10);
        AuditEvent Failure() => new() { Category = TestEventTypes.Category, EventType = "test.failure", Outcome = AuditOutcome.Denied, ReasonCode = "TokenMissing", Attributes = new Dictionary<string, object?> { ["path"] = "/credentials" } };

        for (var i = 0; i < 25; i++)
        {
            await h.Coalescer.AppendCoalescedAsync(Failure(), "203.0.113.9|TokenMissing");
        }

        await h.Coalescer.AppendCoalescedAsync(Failure(), "203.0.113.10|TokenMissing");
        Assert.Equal(2, (await h.RowsAsync()).Count);

        // Still inside the window: a flush writes nothing yet.
        await h.Coalescer.FlushAsync();
        Assert.Equal(2, (await h.RowsAsync()).Count);

        h.Time.Advance(TimeSpan.FromSeconds(11));
        await h.Coalescer.FlushAsync();
        var rows = await h.RowsAsync();
        Assert.Equal(3, rows.Count);
        var summary = rows[^1];
        Assert.Contains("\"suppressedCount\":24", summary.AttributesJson, StringComparison.Ordinal);
        Assert.Equal("TokenMissing", summary.ReasonCode);

        // After the window a new occurrence is a fresh row.
        await h.Coalescer.AppendCoalescedAsync(Failure(), "203.0.113.9|TokenMissing");
        Assert.Equal(4, (await h.RowsAsync()).Count);
    }


    private static AuditEvent CoalesceFailure() => new() { Category = TestEventTypes.Category, EventType = "test.failure", Outcome = AuditOutcome.Denied, ReasonCode = "TokenMissing", Attributes = new Dictionary<string, object?> { ["path"] = "/credentials" } };

    private static int SuppressedTotal(IEnumerable<AuditRecord> rows) =>
        rows.Select(r => System.Text.RegularExpressions.Regex.Match(r.AttributesJson ?? string.Empty, "\"suppressedCount\":([0-9]+)")).Where(m => m.Success).Sum(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// CC-F03: a sustained flood across windows loses no count. A request lands after its window closed and BEFORE any flush ran (the flush runs once per window,
    /// so under a flood it almost never wins); the old window's summary row is written before the new one opens. The summary counts add up to every suppressed failure.
    /// </summary>
    [Fact]
    public async Task Coalescing_SustainedFloodAcrossWindows_LosesNoSuppressedCount()
    {
        using var h = AuditHarness.Create(o => o.CoalesceWindowSeconds = 10);
        const int windows = 5;
        const int perWindow = 25;
        for (var w = 0; w < windows; w++)
        {
            for (var i = 0; i < perWindow; i++)
            {
                await h.Coalescer.AppendCoalescedAsync(CoalesceFailure(), "203.0.113.9|TokenMissing");
            }

            h.Time.Advance(TimeSpan.FromSeconds(11)); // the window closes; NO flush runs
        }

        await h.Coalescer.FlushAsync();
        var rows = await h.RowsAsync();
        var immediate = rows.Count(r => !(r.AttributesJson ?? string.Empty).Contains("suppressedCount", StringComparison.Ordinal));
        Assert.Equal(windows, immediate);
        Assert.Equal((windows * perWindow) - windows, SuppressedTotal(rows));
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
    }

    /// <summary>The same holds under concurrency: many threads across closing windows, and the flush racing the appends, never lose or double a count.</summary>
    [Fact]
    public async Task Coalescing_ConcurrentAppendsAndFlushes_ConserveTheCount()
    {
        using var h = AuditHarness.Create(o => o.CoalesceWindowSeconds = 10);
        const int total = 400;
        var written = 0;
        var tasks = Enumerable.Range(0, 8).Select(t => Task.Run(async () =>
        {
            for (var i = 0; i < total / 8; i++)
            {
                await h.Coalescer.AppendCoalescedAsync(CoalesceFailure(), "203.0.113.9|TokenMissing");
                Interlocked.Increment(ref written);
                if (i % 10 == 0)
                {
                    h.Time.Advance(TimeSpan.FromSeconds(11));
                }

                if (i % 7 == 0)
                {
                    await h.Coalescer.FlushAsync();
                }
            }
        })).ToArray();
        await Task.WhenAll(tasks);
        h.Time.Advance(TimeSpan.FromSeconds(11));
        await h.Coalescer.FlushAsync();

        var rows = await h.RowsAsync();
        var immediate = rows.Count(r => !(r.AttributesJson ?? string.Empty).Contains("suppressedCount", StringComparison.Ordinal));
        Assert.Equal(total, immediate + SuppressedTotal(rows));
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
    }

    /// <summary>
    /// CC-F04: beyond the global per-window cap an occurrence that would open a new key window only increments a counter; the next flush after the window
    /// writes ONE global summary row (reason GlobalCapExceeded) with the count, so the table work of a many-source flood is bounded.
    /// </summary>
    [Fact]
    public async Task Coalescing_GlobalCap_BoundsImmediateRows_AndSummarisesTheRest()
    {
        using var h = AuditHarness.Create(o =>
        {
            o.CoalesceWindowSeconds = 10;
            o.CoalesceMaxImmediatePerWindow = 5;
        });
        for (var i = 0; i < 20; i++)
        {
            await h.Coalescer.AppendCoalescedAsync(CoalesceFailure(), $"198.51.100.{i}|TokenMissing");
        }

        Assert.Equal(5, (await h.RowsAsync()).Count);

        h.Time.Advance(TimeSpan.FromSeconds(11));
        await h.Coalescer.FlushAsync();
        var rows = await h.RowsAsync();
        Assert.Equal(6, rows.Count);
        var global = rows[^1];
        Assert.Equal(AuditCoalescingWriter.CappedReasonCode, global.ReasonCode);
        Assert.Contains("\"suppressedCount\":15", global.AttributesJson, StringComparison.Ordinal);
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);

        // The next window admits immediate rows again.
        await h.Coalescer.AppendCoalescedAsync(CoalesceFailure(), "198.51.100.200|TokenMissing");
        Assert.Equal(7, (await h.RowsAsync()).Count);
    }

    /// <summary>A negative cap is refused by the options; zero disables the cap.</summary>
    [Fact]
    public async Task Coalescing_CapOfZero_DisablesTheCap_AndNegativeIsRefused()
    {
        Assert.Throws<InvalidOperationException>(() => AuditHarness.Create(o => o.CoalesceMaxImmediatePerWindow = -1));
        using var h = AuditHarness.Create(o => o.CoalesceMaxImmediatePerWindow = 0);
        for (var i = 0; i < 150; i++)
        {
            await h.Coalescer.AppendCoalescedAsync(CoalesceFailure(), $"198.51.100.{i % 250}|k{i}");
        }

        Assert.Equal(150, (await h.RowsAsync()).Count);
    }

    /// <summary>A coalesced write that fails never throws (a denial is still returned).</summary>
    [Fact]
    public async Task Coalescing_NeverThrows_WhenTheStoreIsDown()
    {
        using var h = AuditHarness.Create(connections: new SwitchableConnections());
        await h.Coalescer.AppendCoalescedAsync(new AuditEvent { Category = TestEventTypes.Category, EventType = "test.failure" }, "k");
    }

    /// <summary>Events queued while the database is unreachable are written after it comes up (start-up ordering), in order.</summary>
    [Fact]
    public async Task BufferedSink_FlushesAfterTheFirstSuccessfulConnection()
    {
        var connections = new SwitchableConnections();
        using var h = AuditHarness.Create(o => o.BufferRetryDelayMs = 50, connections);
        var sink = new AuditBackgroundSink(h.Writer, h.Context, h.Options, NullLogger<AuditBackgroundSink>.Instance);
        await sink.StartAsync(CancellationToken.None);
        for (var i = 0; i < 3; i++)
        {
            sink.Enqueue(new AuditEvent { Category = TestEventTypes.Category, EventType = TestEventTypes.Main, Attributes = new Dictionary<string, object?> { ["note"] = "early" + i } });
        }

        await Task.Delay(300);
        Assert.True(connections.Refused > 0);
        connections.Up = true;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        List<AuditRecord> rows;
        do
        {
            await Task.Delay(100);
            rows = await h.RowsAsync();
        }
        while (rows.Count < 3 && DateTime.UtcNow < deadline);

        await sink.StopAsync(CancellationToken.None);
        Assert.Equal(new[] { "{\"note\":\"early0\"}", "{\"note\":\"early1\"}", "{\"note\":\"early2\"}" }, rows.Select(r => r.AttributesJson).ToArray());
        Assert.True((await h.Verifier.VerifyAsync(new AuditVerifyRange())).Ok);
    }

    /// <summary>A full buffer drops the OLDEST queued event and counts the drop.</summary>
    [Fact]
    public async Task BufferedSink_DropsTheOldest_WhenFull()
    {
        using var h = AuditHarness.Create(o => o.BufferCapacity = 3);
        var sink = new AuditBackgroundSink(h.Writer, h.Context, h.Options, NullLogger<AuditBackgroundSink>.Instance);
        for (var i = 0; i < 5; i++)
        {
            sink.Enqueue(new AuditEvent { Category = TestEventTypes.Category, EventType = TestEventTypes.Main, Attributes = new Dictionary<string, object?> { ["note"] = "e" + i } });
        }

        Assert.Equal(2, sink.Dropped);
        await sink.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(20);
        List<AuditRecord> rows;
        do
        {
            await Task.Delay(100);
            rows = await h.RowsAsync();
        }
        while (rows.Count < 3 && DateTime.UtcNow < deadline);

        await sink.StopAsync(CancellationToken.None);
        Assert.Equal(new[] { "{\"note\":\"e2\"}", "{\"note\":\"e3\"}", "{\"note\":\"e4\"}" }, rows.Select(r => r.AttributesJson).ToArray());
    }
}
