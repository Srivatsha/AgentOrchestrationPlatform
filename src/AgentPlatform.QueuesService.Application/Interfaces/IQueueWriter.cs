// File: IQueueWriter.cs
// Exact signature from component-technical-specification.md §16 - byte-identical to the "Core
// contracts" block, including its remarks. Called by workflow nodes and external producers (SRP:
// kept entirely separate from IQueueConsumer's claim/complete/fail surface - a producer never pulls
// in a consumer's capability).

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Adds work items to a queue. Called by workflow nodes and external producers.</summary>
public interface IQueueWriter
{
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold queues.manage in their own ambient tenant
    ///    (see EfQueueWriter.cs's header for why "the caller's own ambient tenant" is the correct
    ///    scope here).
    /// 2. Resolve queueId through the ambient-tenant-filtered queues.WorkQueues table; a queue
    ///    belonging to a different tenant or that does not exist throws QueueNotFoundException -
    ///    both cases collapse to the same result, by design.
    /// 3. If Reference is provided, this is an insert-first idempotent
    ///    add: a filtered UNIQUE index on (QueueId, Reference) WHERE Reference IS NOT NULL
    ///    (data-model-specification.md §4.1's corrected DDL) makes a retried
    ///    add with the same Reference a no-op (return the existing
    ///    ItemId), the same insert-first pattern already proven in
    ///    IApprovalTaskService.CreateAsync and the Gateway's run-start
    ///    idempotency key.
    /// 4. New items start in QueueItemStatus.New, never any other status.
    /// </remarks>
    Task<Guid> AddItemAsync(Guid queueId, string specificContentJson, string? reference, int priority, DateTime? dueDate);
}
