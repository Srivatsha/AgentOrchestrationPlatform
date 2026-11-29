// File: EfQueueMaintenanceService.cs
// The concrete IQueueMaintenanceService and IQueueStaleClaimRecovery. Deliberately takes TimeProvider by injection (never
// DateTimeOffset.UtcNow/DateTime.UtcNow directly) so this chunk's own Definition of Done item -
// "IQueueMaintenanceService tested with a fake clock" - is satisfiable with zero wall-clock
// waiting, mirroring build-approvals-hitl's SlaMonitorSweepService.cs precedent exactly.
//
// TENANT-ISOLATION-OVERRIDE: this is a system-level background sweep (invoked by this platform's
// own host on a timer, never by an external caller - the identical shape
// SlaMonitorSweepService.RunSweepAsync already established) with no per-request ambient tenant at
// all. It must find every stale InProgress item across every tenant, by design, to requeue it
// platform-wide. Since build-queue-consumer the sweep is ONE raw SQL statement (it has to OUTPUT the items it touched so the worker can audit
// each one, which ExecuteUpdateAsync cannot do), so it bypasses the EF tenant filter by construction instead of through IgnoreQueryFilters(); the
// system-wide reach is the same, the intent is the same, and no tenant filter is being worked around.
//
// RETRY, THEN ABANDON (owner decision 2026-11-08, "option B"): a stale claim (crashed or killed
// worker) is retried automatically while the item has retries left - it goes back to New with its
// claim cleared and "worker stopped" recorded as the last error. Once RetryCount + 1 reaches the
// owning queue's MaxRetries it lands in the persisted Abandoned status (StatusId 5) instead of
// Failed, so a crash is still distinguishable from a genuine processing failure, and it waits for a
// manual re-queue. The New-vs-Abandoned decision reads MaxRetries from the joined queue row inside the same atomic UPDATE.
// A late Complete/Fail from the dead worker is refused either way:
// a retried item has a cleared claim (or a new consumer's), and an Abandoned item keeps the dead
// worker's claim but is no longer InProgress.
//
// LIVE RUNS ARE NEVER RECLAIMED (build-queue-consumer, threat note QC16): an item whose CURRENT claim (queues.QueueItemRuns.ClaimedAt equal to the item's
// StartedAt) has a link whose execution.RunHistory row exists is skipped, however old the claim is. A run paused on an approval for hours is alive; a finished run
// is resolved by the outcome reconcile. An item with no link, or a link whose run row never appeared (a crash between claim and start), is recovered as before.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>The concrete <see cref="IQueueMaintenanceService"/> and <see cref="IQueueStaleClaimRecovery"/>.</summary>
public sealed class EfQueueMaintenanceService : IQueueMaintenanceService, IQueueStaleClaimRecovery
{
    private static readonly byte NewStatusId = QueueItemStatus.New.ToStatusId();
    private static readonly byte InProgressStatusId = QueueItemStatus.InProgress.ToStatusId();
    private static readonly byte AbandonedStatusId = QueueItemStatus.Abandoned.ToStatusId();

    /// <summary>Last error recorded on a stale item that still has retries left and goes back to New.</summary>
    public const string RetriedReason = "Worker stopped: the consumer's claim went stale (no completion within the configured threshold); retried automatically.";

    /// <summary>Last error recorded on a stale item whose retries are used up and is marked Abandoned.</summary>
    public const string AbandonedReason = "Abandoned: the consumer's claim went stale and no retries are left; waiting for a manual re-queue.";

    /// <summary>The single recovery statement (see this file's header). Internal so tests can read the real text.</summary>
    internal const string RecoverSql = @"
DECLARE @recovered TABLE (ItemId UNIQUEIDENTIFIER, QueueId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, ProjectId UNIQUEIDENTIFIER, StatusId TINYINT);
UPDATE i
SET i.RetryCount = i.RetryCount + 1,
    i.StatusId = CASE WHEN i.RetryCount + 1 < q.MaxRetries THEN @NewStatusId ELSE @AbandonedStatusId END,
    i.ProcessedByConsumerId = CASE WHEN i.RetryCount + 1 < q.MaxRetries THEN NULL ELSE i.ProcessedByConsumerId END,
    i.StartedAt = CASE WHEN i.RetryCount + 1 < q.MaxRetries THEN NULL ELSE i.StartedAt END,
    i.EndedAt = CASE WHEN i.RetryCount + 1 < q.MaxRetries THEN NULL ELSE @Now END,
    i.ExceptionMessage = CASE WHEN i.RetryCount + 1 < q.MaxRetries THEN @RetriedReason ELSE @AbandonedReason END
OUTPUT inserted.ItemId, inserted.QueueId, q.TenantId, q.ProjectId, inserted.StatusId
INTO @recovered (ItemId, QueueId, TenantId, ProjectId, StatusId)
FROM queues.QueueItems i
JOIN queues.WorkQueues q ON q.QueueId = i.QueueId
WHERE i.StatusId = @InProgressStatusId
  AND i.StartedAt IS NOT NULL
  AND i.StartedAt < @Cutoff
  AND NOT EXISTS (
        SELECT 1
        FROM queues.QueueItemRuns l
        JOIN execution.RunHistory r ON r.RunId = l.RunId AND r.TenantId = q.TenantId AND r.TriggerId = l.TriggerId
        WHERE l.ItemId = i.ItemId AND l.ClaimedAt = i.StartedAt);
SELECT ItemId, QueueId, TenantId, ProjectId, StatusId FROM @recovered;";

    private readonly QueuesDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the sweep service.</summary>
    /// <param name="db">The EF Core context - used only as the connection source for the system-wide recovery statement, see this file's header.</param>
    /// <param name="timeProvider">Source of the current time - the fake-clock seam this chunk's Definition of Done depends on.</param>
    public EfQueueMaintenanceService(QueuesDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Delegate to <see cref="RecoverAsync"/> and discard the report, so the void contract and the reporting one are the same code.
    /// </remarks>
    public async Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold) =>
        await RecoverAsync(staleThreshold).ConfigureAwait(false);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the current time from the injected TimeProvider (never UtcNow directly).
    /// 2. Compute the stale cutoff: now - staleThreshold.
    /// 3. Run RecoverSql: one atomic UPDATE, system-wide, over every InProgress item with StartedAt before the cutoff whose current claim has no linked run row.
    ///    Per row, against the owning queue's MaxRetries: retries left (RetryCount + 1 &lt; MaxRetries) goes back to New with claim and times cleared and RetriedReason
    ///    recorded; retries used up is Abandoned (EndedAt = now, AbandonedReason), keeping ProcessedByConsumerId and StartedAt so a late Complete/Fail from the dead worker
    ///    fails the InProgress/claim predicate and is refused. It waits for a manual re-queue (IWorkQueueManagementService.RequeueItemAsync), which resets retries.
    /// 4. Read the OUTPUT rows into the report.
    /// </remarks>
    public async Task<IReadOnlyList<RecoveredQueueItem>> RecoverAsync(TimeSpan staleThreshold)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var cutoff = now - staleThreshold;

        var connection = _db.Database.GetDbConnection();
        await _db.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            await using var command = (SqlCommand)connection.CreateCommand();
            command.CommandText = RecoverSql;
            command.Parameters.AddWithValue("@NewStatusId", NewStatusId);
            command.Parameters.AddWithValue("@AbandonedStatusId", AbandonedStatusId);
            command.Parameters.AddWithValue("@InProgressStatusId", InProgressStatusId);
            command.Parameters.AddWithValue("@Now", now);
            command.Parameters.AddWithValue("@Cutoff", cutoff);
            command.Parameters.AddWithValue("@RetriedReason", RetriedReason);
            command.Parameters.AddWithValue("@AbandonedReason", AbandonedReason);

            var recovered = new List<RecoveredQueueItem>();
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            while (await reader.ReadAsync().ConfigureAwait(false))
            {
                recovered.Add(new RecoveredQueueItem(
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.GetGuid(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3),
                    QueueItemStatusExtensions.ParseStatusId(reader.GetByte(4))));
            }

            return recovered;
        }
        finally
        {
            await _db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}
