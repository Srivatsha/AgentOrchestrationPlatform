// File: QueuesDbContext.cs
// The single EF Core DbContext for this component, for every table under the queues schema.
//
// TENANT ISOLATION. WorkQueueRecord carries a real TenantId column and implements IHasTenant, so
// ApplyTenantFilters attaches a real global query filter to it directly - the simplest case the
// Multi-Tenancy library supports, and the one build-projects-service's own ProjectRecord already
// proved for real. QueueItemRecord carries NO TenantId column of its own
// (data-model-specification.md §4.1), so it is NOT IHasTenant and gets no filter of its own.
//
// TWO DIFFERENT TENANT-ISOLATION SHAPES IN THIS ONE COMPONENT - BOTH DOCUMENTED, NEITHER SILENT:
//   (a) EfQueueWriter.AddItemAsync and EfQueueConsumer.CompleteAsync/FailAsync are ordinary EF Core
//       LINQ queries. They resolve QueueItemRecord's owning tenant/queue either directly through
//       this context's own ambient-tenant-filtered `WorkQueues` DbSet (AddItemAsync) or via
//       QueueItemRecord.Queue's navigation property inside a Where/ExecuteUpdateAsync clause
//       (FailAsync's MaxRetries lookup) - EF Core applies the SAME global query filter to a
//       navigation reference as it does to the DbSet directly, so `i.Queue.TenantId` is already
//       tenant-safe without a second, hand-rolled filtering mechanism. This is the identical
//       "resolve through the real, filtered parent" pattern build-approvals-hitl proved for
//       ApprovalTasks/RunHistory and build-projects-service proved for ProjectMembers/Projects.
//   (b) EfQueueConsumer.ClaimNextAsync is necessarily raw ADO.NET (no ORM can express
//       UPDATE...TOP(1)...ORDER BY...OUTPUT in one statement, per this chunk's own SKILL.md) and
//       therefore bypasses this context (and its query filters) entirely. Its own SQL text joins
//       queues.WorkQueues and checks TenantId explicitly - see EfQueueConsumer.cs's own header.
//
// THE ONE DELIBERATE, MARKER-COMMENTED EXCEPTION. EfQueueMaintenanceService.RequeueAbandonedItemsAsync
// is a system-level background sweep with no per-request ambient tenant at all (the same shape
// build-approvals-hitl's own SLA monitor sweep already established) - it must resolve every stale
// item across every tenant, by design. Its one query touching the `Queue` navigation therefore calls
// .IgnoreQueryFilters() explicitly, marked per the grep-checked "// TENANT-ISOLATION-OVERRIDE:"
// convention build-multitenancy-library's own IgnoreQueryFiltersConventionTests already establishes
// and enforces repository-wide.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core context for every table this component owns under the <c>queues</c> schema.</summary>
public sealed class QueuesDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>queues.WorkQueues</c> - owned by this component. The one table protected by a
    /// real global tenant query filter.</summary>
    public DbSet<WorkQueueRecord> WorkQueues => Set<WorkQueueRecord>();

    /// <summary><c>queues.QueueItems</c> - owned by this component. Protected only transitively,
    /// either through <see cref="WorkQueues"/> or the <c>Queue</c> navigation - see this file's
    /// header.</summary>
    public DbSet<QueueItemRecord> QueueItems => Set<QueueItemRecord>();

    /// <summary><c>queues.QueueItemRuns</c> - the item-to-run link of the queue consumer (build-queue-consumer). Reached only through an item.</summary>
    public DbSet<QueueItemRunRecord> QueueItemRuns => Set<QueueItemRunRecord>();
    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor. A host running the
    /// maintenance sweep registers the same concrete type but never resolves a tenant into it - see
    /// this file's header for why that is safe as long as that sweep's own query uses
    /// <c>IgnoreQueryFilters()</c>.</param>
    public QueuesDbContext(DbContextOptions<QueuesDbContext> options, ITenantContextAccessor tenantContextAccessor)
        : base(options)
    {
        TenantContextAccessor = tenantContextAccessor;
    }

    /// <summary>
    /// Applies every entity configuration and the Multi-Tenancy library's global tenant filter.
    /// </summary>
    /// <param name="modelBuilder">The model builder EF Core provides.</param>
    /// <remarks>
    /// Steps:
    /// 1. Apply every IEntityTypeConfiguration in this assembly.
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: only WorkQueueRecord) and attaches the real Multi-Tenancy library's
    ///    global query filter to it - never a locally-reimplemented equivalent.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new WorkQueueRecordConfiguration());
        modelBuilder.ApplyConfiguration(new QueueItemRecordConfiguration());
        modelBuilder.ApplyConfiguration(new QueueItemRunRecordConfiguration());
        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
