// File: WorkQueueRecord.cs
// The EF Core-mapped persistence shape for queues.WorkQueues - the one table in this component's
// schema that carries a real TenantId column directly (data-model-specification.md §4.1), so -
// exactly like build-projects-service's ProjectRecord - this is the record type
// TenantQueryFilterExtensions.ApplyTenantFilters' reflection scan finds and protects with a real
// global query filter. queues.QueueItems (QueueItemRecord, the other table this component owns)
// carries no TenantId column of its own and is instead protected transitively by always resolving
// through this filtered DbSet first - see QueuesDbContext.cs's header.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>queues.WorkQueues</c>.</summary>
public sealed class WorkQueueRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid QueueId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>Optional owning project.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The queue's display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>How many times <c>FailAsync</c> may requeue an item before it is moved to Failed.</summary>
    public int MaxRetries { get; set; }

    /// <summary>Creation timestamp, UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
