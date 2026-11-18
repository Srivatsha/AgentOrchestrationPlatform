// File: IQueueConsumer.cs
// Exact, CORRECTED 2026-10-02 signature from component-technical-specification.md §16 - see that
// section's remarks, reproduced verbatim below, for ClaimNextAsync's tenantId parameter and the
// raw-SQL/tenant-join requirement this chunk's entire pre-start review process centered on.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>Claims, completes, or fails items. Called by whatever is consuming the queue.</summary>
public interface IQueueConsumer
{
    /// <remarks>
    /// Steps:
    /// 1. Claim exactly one item via a single conditional UPDATE
    ///    (WHERE Status = 'New' AND QueueId = @queueId, ordered by the
    ///    configured IQueueClaimStrategy, TOP(1), OUTPUT the claimed
    ///    row) — never read-then-write; two concurrent consumers racing
    ///    for the same item must never both succeed, the identical
    ///    reasoning already proven in IApprovalTaskService.ResolveAsync.
    /// 2. Stamp ProcessedByConsumerId and StartedAt atomically with the
    ///    claim, in the same statement.
    /// 3. queues.QueueItems carries no TenantId of its own (§5.1's 3NF
    ///    argument — it would be functionally dependent on QueueId,
    ///    duplicating a value reachable through the parent row). Because
    ///    this UPDATE is necessarily raw SQL (no ORM can express an
    ///    UPDATE...TOP(1)...ORDER BY...OUTPUT in one statement), it
    ///    bypasses the Multi-Tenancy library's EF query filters entirely
    ///    — the WHERE clause must itself join queues.WorkQueues and
    ///    require WorkQueues.TenantId = the caller's tenant, the same
    ///    through-the-tenant-filtered-parent pattern build-approvals-hitl
    ///    already proved for hitl.ApprovalTasks (EfApprovalTaskStore).
    /// 4. The caller must also hold queues.manage, checked via the ambient
    ///    ICallerContextAccessor against the explicit tenantId parameter above
    ///    (not an ambient tenant accessor - this method's whole point is to work
    ///    without one, since the tenant check it performs is already explicit).
    /// </remarks>
    Task<QueueItem?> ClaimNextAsync(Guid queueId, Guid consumerId, Guid tenantId);

    /// <remarks>Conditional update WHERE Status = 'InProgress' AND
    /// ProcessedByConsumerId = @consumerId — a consumer can only complete
    /// or fail the specific item it claimed, never another consumer's.</remarks>
    Task CompleteAsync(Guid itemId, Guid consumerId, string? outputJson);

    /// <remarks>On failure, increments RetryCount; if it has not reached
    /// the queue's configured MaxRetries, resets Status to New (eligible
    /// to be claimed again) rather than Failed.</remarks>
    Task FailAsync(Guid itemId, Guid consumerId, string exceptionMessage);
}
