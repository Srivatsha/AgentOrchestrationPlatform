// File: EfQueueMaintenanceService.cs
// The concrete IQueueMaintenanceService. Deliberately takes TimeProvider by injection (never
// DateTimeOffset.UtcNow/DateTime.UtcNow directly) so this chunk's own Definition of Done item -
// "IQueueMaintenanceService tested with a fake clock" - is satisfiable with zero wall-clock
// waiting, mirroring build-approvals-hitl's SlaMonitorSweepService.cs precedent exactly.
//
// TENANT-ISOLATION-OVERRIDE: this is a system-level background sweep (invoked by this platform's
// own Worker host on a timer, never by an external caller - the identical shape
// SlaMonitorSweepService.RunSweepAsync already established) with no per-request ambient tenant at
// all. It must find every stale InProgress item across every tenant, by design, to requeue it
// platform-wide. The query here calls IgnoreQueryFilters() explicitly - without it, the global
// tenant filter would invoke ITenantContextAccessor.Current, which throws
// TenantContextNotSetException for a host that never resolves an ambient tenant (see
// AgentPlatform.MultiTenancy.Infrastructure.Middleware.
// TenantContextAccessor.cs's own header). This is never a second, hand-rolled tenant-filtering
// mechanism duplicating what the library already does elsewhere - it is this component's one
// deliberate, marker-commented exception to it, the same convention
// build-multitenancy-library's own IgnoreQueryFiltersConventionTests enforces repository-wide.
//
// RETRY, THEN ABANDON (owner decision 2026-11-08, "option B"): a stale claim (crashed or killed
// worker) is retried automatically while the item has retries left - it goes back to New with its
// claim cleared and "worker stopped" recorded as the last error. Once RetryCount + 1 reaches the
// owning queue's MaxRetries it lands in the persisted Abandoned status (StatusId 5) instead of
// Failed, so a crash is still distinguishable from a genuine processing failure, and it waits for a
// manual re-queue. The New-vs-Abandoned decision reads MaxRetries through a correlated subquery
// inside the same atomic ExecuteUpdateAsync (EF cannot join inside SetProperty), the same shape
// EfQueueConsumer.FailAsync uses. A late Complete/Fail from the dead worker is refused either way:
// a retried item has a cleared claim (or a new consumer's), and an Abandoned item keeps the dead
// worker's claim but is no longer InProgress.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>The concrete <see cref="IQueueMaintenanceService"/>.</summary>
public sealed class EfQueueMaintenanceService : IQueueMaintenanceService
{
    private static readonly byte NewStatusId = QueueItemStatus.New.ToStatusId();
    private static readonly byte InProgressStatusId = QueueItemStatus.InProgress.ToStatusId();
    private static readonly byte AbandonedStatusId = QueueItemStatus.Abandoned.ToStatusId();

    /// <summary>Last error recorded on a stale item that still has retries left and goes back to New.</summary>
    public const string RetriedReason = "Worker stopped: the consumer's claim went stale (no completion within the configured threshold); retried automatically.";

    /// <summary>Last error recorded on a stale item whose retries are used up and is marked Abandoned.</summary>
    public const string AbandonedReason = "Abandoned: the consumer's claim went stale and no retries are left; waiting for a manual re-queue.";

    private readonly QueuesDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the sweep service.</summary>
    /// <param name="db">The EF Core context - queried with <c>IgnoreQueryFilters()</c>, see this file's header.</param>
    /// <param name="timeProvider">Source of the current time - the fake-clock seam this chunk's Definition of Done depends on.</param>
    public EfQueueMaintenanceService(QueuesDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the current time from the injected TimeProvider (never UtcNow directly).
    /// 2. Compute the stale cutoff: now - staleThreshold.
    /// 3. In ONE atomic ExecuteUpdateAsync call (system-wide, IgnoreQueryFilters - see this file's
    ///    header), take every InProgress item whose StartedAt is older than the cutoff and set
    ///    RetryCount + 1. Then decide per row against the owning queue's MaxRetries:
    ///    - retries left (RetryCount + 1 &lt; MaxRetries): back to New, with ProcessedByConsumerId,
    ///      StartedAt and EndedAt cleared so ClaimNextAsync picks it up again, and
    ///      ExceptionMessage = RetriedReason;
    ///    - retries used up: Abandoned, EndedAt = now and ExceptionMessage = AbandonedReason.
    ///      ProcessedByConsumerId and StartedAt are kept, so a late Complete/Fail from the dead
    ///      worker fails the InProgress/claim predicate and is refused. It waits for a manual
    ///      re-queue (IWorkQueueManagementService.RequeueItemAsync), which resets retries.
    /// </remarks>
    public async Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var cutoff = now - staleThreshold;

        // TENANT-ISOLATION-OVERRIDE: system-level sweep across every tenant - see this file's header.
        await _db.QueueItems
            // TENANT-ISOLATION-OVERRIDE: as above; this sweep runs with no ambient tenant.
            .IgnoreQueryFilters()
            .Where(i => i.StatusId == InProgressStatusId && i.StartedAt != null && i.StartedAt < cutoff)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.RetryCount, i => i.RetryCount + 1)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.StatusId, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? NewStatusId : AbandonedStatusId)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.ProcessedByConsumerId, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (Guid?)null : i.ProcessedByConsumerId)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.StartedAt, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : i.StartedAt)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.EndedAt, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : now)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.ExceptionMessage, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? RetriedReason : AbandonedReason))
            .ConfigureAwait(false);
    }
}
