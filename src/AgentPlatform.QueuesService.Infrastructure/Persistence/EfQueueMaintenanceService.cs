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
// platform-wide. The one query here that touches the ambient-tenant-filtered WorkQueueRecord (via a
// correlated scalar subquery resolving MaxRetries - see EfQueueConsumer.cs's own header for why this
// is a subquery, not a navigation-property reference: the navigation shape empirically failed to
// translate inside ExecuteUpdateAsync's SetProperty) therefore calls IgnoreQueryFilters()
// explicitly - without it, evaluating that subquery against `_db.WorkQueues` would invoke
// ITenantContextAccessor.Current, which throws TenantContextNotSetException for a host that never
// resolves an ambient tenant (see AgentPlatform.MultiTenancy.Infrastructure.Middleware.
// TenantContextAccessor.cs's own header). This is never a second, hand-rolled tenant-filtering
// mechanism duplicating what the library already does elsewhere - it is this component's one
// deliberate, marker-commented exception to it, the same convention
// build-multitenancy-library's own IgnoreQueryFiltersConventionTests enforces repository-wide.
//
// REQUEUED EXACTLY LIKE AN EXPLICIT FailAsync, per component-technical-specification.md §16's own
// remarks: the same single atomic ExecuteUpdateAsync shape as EfQueueConsumer.FailAsync -
// incrementing RetryCount and deciding New-vs-Failed against the owning queue's MaxRetries inside
// one statement - applied here to every stale row at once instead of one row keyed by ItemId.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>The concrete <see cref="IQueueMaintenanceService"/>.</summary>
public sealed class EfQueueMaintenanceService : IQueueMaintenanceService
{
    private static readonly byte NewStatusId = QueueItemStatus.New.ToStatusId();
    private static readonly byte InProgressStatusId = QueueItemStatus.InProgress.ToStatusId();
    private static readonly byte FailedStatusId = QueueItemStatus.Failed.ToStatusId();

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
    ///    header), requeue every InProgress item whose StartedAt is older than the cutoff - exactly
    ///    like FailAsync's own RetryCount-vs-MaxRetries decision, applied in bulk.
    /// </remarks>
    public async Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var cutoff = now - staleThreshold;
        const string abandonedReason = "Abandoned: claim exceeded the configured stale threshold and was requeued by the maintenance sweep.";

        // TENANT-ISOLATION-OVERRIDE: system-level sweep across every tenant - see this file's header.
        await _db.QueueItems
            // TENANT-ISOLATION-OVERRIDE: as above; this sweep runs with no ambient tenant.
            .IgnoreQueryFilters()
            .Where(i => i.StatusId == InProgressStatusId && i.StartedAt != null && i.StartedAt < cutoff)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.RetryCount, i => i.RetryCount + 1)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.StatusId, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? NewStatusId : FailedStatusId)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.ProcessedByConsumerId, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (Guid?)null : i.ProcessedByConsumerId)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.StartedAt, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : i.StartedAt)
                // TENANT-ISOLATION-OVERRIDE: reads the item's own queue's MaxRetries in the same cross-tenant sweep; see this file's header.
                .SetProperty(i => i.EndedAt, i => (i.RetryCount + 1 < _db.WorkQueues.IgnoreQueryFilters().Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : now)
                .SetProperty(i => i.ExceptionMessage, abandonedReason))
            .ConfigureAwait(false);
    }
}
