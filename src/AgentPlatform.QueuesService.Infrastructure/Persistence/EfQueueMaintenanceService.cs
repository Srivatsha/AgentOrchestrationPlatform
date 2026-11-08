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
// ABANDONED, NOT REQUEUED (changed 2026-11, build-queue-operations, owner decision 2026-11-07): a
// stale claim now lands in the real, persisted Abandoned status (StatusId 5) so a crashed worker is
// distinguishable from a genuine failure. One atomic ExecuteUpdateAsync over every stale row; the
// owning queue's MaxRetries is no longer consulted, so the old correlated subquery (and its
// per-column IgnoreQueryFilters markers) is gone. The dead worker's claim is kept, and Abandoned
// items are never auto-retried: an operator re-queues them manually.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>The concrete <see cref="IQueueMaintenanceService"/>.</summary>
public sealed class EfQueueMaintenanceService : IQueueMaintenanceService
{
    private static readonly byte InProgressStatusId = QueueItemStatus.InProgress.ToStatusId();
    private static readonly byte AbandonedStatusId = QueueItemStatus.Abandoned.ToStatusId();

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
    ///    header), mark every InProgress item whose StartedAt is older than the cutoff Abandoned:
    ///    RetryCount + 1, EndedAt = now, ExceptionMessage = the abandoned reason. ProcessedByConsumerId
    ///    and StartedAt are kept, so a late Complete/Fail from the dead worker still fails the
    ///    InProgress/claim predicate and is refused. The item is NOT retried automatically: it waits
    ///    for a manual re-queue (IWorkQueueManagementService.RequeueItemAsync), which resets retries.
    /// </remarks>
    public async Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var cutoff = now - staleThreshold;
        const string abandonedReason = "Abandoned: the consumer's claim went stale (no completion within the configured threshold); waiting for a manual re-queue.";

        // TENANT-ISOLATION-OVERRIDE: system-level sweep across every tenant - see this file's header.
        await _db.QueueItems
            // TENANT-ISOLATION-OVERRIDE: as above; this sweep runs with no ambient tenant.
            .IgnoreQueryFilters()
            .Where(i => i.StatusId == InProgressStatusId && i.StartedAt != null && i.StartedAt < cutoff)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.StatusId, AbandonedStatusId)
                .SetProperty(i => i.RetryCount, i => i.RetryCount + 1)
                .SetProperty(i => i.EndedAt, now)
                .SetProperty(i => i.ExceptionMessage, abandonedReason))
            .ConfigureAwait(false);
    }
}
