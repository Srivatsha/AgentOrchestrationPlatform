// File: IWorkQueueManagementService.cs
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules): component-technical-
// specification.md §16 specified IQueueWriter (add items) and IQueueConsumer (claim/complete/
// fail) but never a way to create a queue in the first place, or to list queues/items for a
// management UI - a real gap, not an oversight carried forward deliberately. This interface is
// additive: it does not change IQueueWriter/IQueueConsumer's existing, already-Approved contracts.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>Queue lifecycle management and listing - the Console's Queues module.</summary>
public interface IWorkQueueManagementService
{
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold queues.manage in their own ambient tenant.
    /// 2. Insert a new queues.WorkQueues row for the ambient tenant (and optional project).
    /// 3. Return the new queue's id.
    /// </remarks>
    Task<Guid> CreateQueueAsync(string name, int maxRetries, Guid? projectId);

    /// <summary>Lists queues in the ambient tenant, with a live per-status item count for each -
    /// read-only, not gated behind queues.manage (same "reads are open, writes are gated"
    /// asymmetry component-technical-specification.md §15 already established for Projects).
    /// Added 2026-10-30 (flat project scoping): with <paramref name="projectId"/> given, narrowed
    /// to that project's own queues (the console's per-project Queues tab); with it null,
    /// unfiltered, exactly the prior behavior.</summary>
    /// <param name="projectId">Optional project filter.</param>
    Task<IReadOnlyList<WorkQueueSummary>> ListQueuesAsync(Guid? projectId = null);

    /// <summary>Lists items in one queue, newest first. Read-only; the queue must belong to the
    /// ambient tenant or this throws QueueNotFoundException, collapsing "wrong tenant" and
    /// "does not exist" into the same outcome.</summary>
    /// <param name="queueId">The queue to list.</param>
    /// <param name="page">Zero-based page index.</param>
    /// <param name="pageSize">Items per page.</param>
    /// <param name="status">Optional status filter (additive, queue operations); null lists every status.</param>
    /// <param name="batchId">Optional batch id filter (build-queue-dispatch); null lists every batch.</param>
    /// <param name="category">Optional failure category filter, Business or System (the last ended attempt's category); null lists every item.</param>
    Task<IReadOnlyList<QueueItemSummary>> ListItemsAsync(Guid queueId, int page, int pageSize, QueueItemStatus? status = null, string? batchId = null, string? category = null);

    /// <summary>Same query as <see cref="ListItemsAsync"/> but also returns the total number of items
    /// matching the filter, so the Console can page. Read-only; same not-found collapse.</summary>
    /// <param name="queueId">The queue to list.</param>
    /// <param name="page">Zero-based page index.</param>
    /// <param name="pageSize">Items per page.</param>
    /// <param name="status">Optional status filter; null lists every status.</param>
    /// <param name="batchId">Optional batch id filter (build-queue-dispatch); null lists every batch.</param>
    /// <param name="category">Optional failure category filter, Business or System; null lists every item.</param>
    Task<QueueItemPage> ListItemsPageAsync(Guid queueId, int page, int pageSize, QueueItemStatus? status = null, string? batchId = null, string? category = null);

    /// <summary>Reads one item with its full attempts history. Read-only; the queue must belong to the ambient tenant and hold the item, else QueueItemNotFoundException (the same answer for a
    /// missing, foreign or wrong-queue item).</summary>
    /// <param name="queueId">The queue the item belongs to.</param>
    /// <param name="itemId">The item.</param>
    Task<QueueItemDetail> GetItemDetailAsync(Guid queueId, Guid itemId);

    /// <summary>Manually re-queues one Failed or Abandoned item (component-technical-specification.md
    /// section 16, queue operations).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller unless they hold queues.manage, before any item lookup (403).
    /// 2. Run ONE conditional UPDATE keyed on ItemId, StatusId in (Failed, Abandoned) and the item's
    ///    queue resolving through the tenant-filtered WorkQueues: StatusId = New, RetryCount = 0,
    ///    ProcessedByConsumerId/StartedAt/EndedAt cleared, ExceptionMessage kept until the next attempt
    ///    replaces it. A concurrent claim only sees New rows and a second re-queue sees New, so
    ///    neither can race it.
    /// 3. Zero rows: a read-only diagnostic throws QueueItemNotFoundException for an unknown or
    ///    foreign item (indistinguishable) or QueueItemNotRequeueableException (409) for an item
    ///    in another state.
    /// </remarks>
    /// <param name="itemId">The item to re-queue.</param>
    /// <param name="queueId">Optional: when given, the item must also belong to this queue or it is reported as not found.</param>
    Task RequeueItemAsync(Guid itemId, Guid? queueId = null);
}
