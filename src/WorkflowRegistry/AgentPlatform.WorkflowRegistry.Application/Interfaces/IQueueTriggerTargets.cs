// File: IQueueTriggerTargets.cs
// What a Queue trigger needs to know about the queue it points at and the tenant's ceiling (build-queue-consumer). A port, so the Registry never reads the queues schema itself:
// the answer comes from the Queues tables through a small SQL implementation in Registry.Infrastructure. The tenant is ALWAYS an explicit argument (never ambient and never
// from the request), so the same port serves the admin routes (tenant of the signed-in caller) and the background worker (tenant derived from the trigger's workflow).

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>A queue as a trigger target: it exists in the asked tenant, and may belong to a project.</summary>
/// <param name="QueueId">The queue.</param>
/// <param name="ProjectId">The queue's project, or null for a tenant-level queue.</param>
public sealed record QueueTarget(Guid QueueId, Guid? ProjectId);

/// <summary>Looks up trigger targets and the tenant's Queue trigger ceiling.</summary>
public interface IQueueTriggerTargets
{
    /// <summary>The hard default of the per-trigger concurrency ceiling when a tenant has no quota row (also the column default of migration 0059).</summary>
    public const int DefaultConcurrencyCeiling = 5;

    /// <summary>Finds a queue by id in a tenant.</summary>
    /// <param name="tenantId">The tenant that must own the queue.</param>
    /// <param name="queueId">The queue id from the trigger configuration.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The target, or null when no such queue exists in that tenant (a foreign and a missing queue are the same answer).</returns>
    Task<QueueTarget?> FindQueueAsync(Guid tenantId, Guid queueId, CancellationToken cancellationToken = default);

    /// <summary>Reads the tenant's ceiling for one Queue trigger's concurrent runs.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns><c>tenancy.TenantQuotas.MaxQueueTriggerConcurrency</c>, or <see cref="DefaultConcurrencyCeiling"/> when the tenant has no row.</returns>
    Task<int> GetConcurrencyCeilingAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
