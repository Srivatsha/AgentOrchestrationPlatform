// File: QueueItemRecord.cs
// The EF Core-mapped persistence shape for queues.QueueItems. Deliberately does NOT implement
// IHasTenant: this table has no TenantId (or ProjectId) column of its own - data-model-
// specification.md §5.1's 3NF argument, both would be functionally dependent on QueueId, duplicating
// a value already reachable through the parent queues.WorkQueues row. See QueuesDbContext.cs's
// header for the full account of how tenant isolation is enforced here instead.
//
// Deliberately carries NO `Queue` navigation property to WorkQueueRecord: a navigation-property
// reference (`i.Queue.MaxRetries`) was tried so EfQueueConsumer.FailAsync/
// EfQueueMaintenanceService.RequeueAbandonedItemsAsync could compare RetryCount against the owning
// queue's MaxRetries inside one atomic ExecuteUpdateAsync statement, but it empirically failed to
// translate ("Translation of member 'Queue' on entity type 'QueueItemRecord' failed... commonly
// occurs when the specified member is unmapped") against this EF Core 8.0.10 version's
// ExecuteUpdateAsync SetProperty translator - confirmed against the real database, not assumed from
// documentation examples for a different EF version. Both call sites instead use a correlated
// scalar subquery directly against `_db.WorkQueues` (`.Where(q => q.QueueId == i.QueueId).Select(q
// => q.MaxRetries).First()`), the one shape proven to translate - see EfQueueConsumer.cs's own
// header for the full account.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>queues.QueueItems</c>.</summary>
public sealed class QueueItemRecord
{
    /// <summary>Primary key.</summary>
    public Guid ItemId { get; set; }

    /// <summary>FK to <c>queues.WorkQueues</c> - the only path to this row's owning tenant/project.</summary>
    public Guid QueueId { get; set; }

    /// <summary>The <c>ref.QueueItemStatusCodes.StatusId</c> this item is currently in.</summary>
    public byte StatusId { get; set; }

    /// <summary>Claim ordering priority - higher claims first, per <c>IX_QueueItems_Claimable</c>'s column order.</summary>
    public int Priority { get; set; }

    /// <summary>The validated JSON payload a consumer is meant to process.</summary>
    public string SpecificContent { get; set; } = string.Empty;

    /// <summary>Optional idempotent-add key - see <c>UQ_QueueItems_Queue_Reference</c>'s filtered-index header.</summary>
    public string? Reference { get; set; }

    /// <summary>How many times this item has already been failed and retried.</summary>
    public int RetryCount { get; set; }

    /// <summary>The consumer id currently holding this item's claim, once claimed.</summary>
    public Guid? ProcessedByConsumerId { get; set; }

    /// <summary>When this item was added.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the current (or most recent) claim was taken.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>When this item reached a terminal state.</summary>
    public DateTime? EndedAt { get; set; }

    /// <summary>Optional caller-supplied due date.</summary>
    public DateTime? DueDate { get; set; }

    /// <summary>The consumer-reported output, once <c>CompleteAsync</c> succeeds.</summary>
    public string? OutputData { get; set; }

    /// <summary>The most recent failure's message, once <c>FailAsync</c> is called at least once.</summary>
    public string? ExceptionMessage { get; set; }

    /// <summary>The author's grouping text of one dispatch (build-queue-dispatch), or null.</summary>
    public string? BatchId { get; set; }

    /// <summary>The run whose Add to queue step created the item, or null for any other source (build-queue-dispatch).</summary>
    public Guid? AddedByRunId { get; set; }

    /// <summary>The step key of that run's step (idempotency key with the run and queue), or null.</summary>
    public string? AddedByNodeKey { get; set; }

    /// <summary>How many dispatch hops produced the item, or null when no run added it.</summary>
    public byte? DispatchDepth { get; set; }

    /// <summary>Where the item came from and its input reporting fields, as JSON written once at add (a trigger refuses later changes); null for items added before migration 0076.</summary>
    public string? InputMetadata { get; set; }

    /// <summary>The attempts history and summary, as JSON written by the queue consumer; null until the first claim.</summary>
    public string? AttemptsData { get; set; }
}
