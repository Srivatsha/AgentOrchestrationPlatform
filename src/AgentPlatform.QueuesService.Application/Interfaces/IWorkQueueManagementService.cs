// File: IWorkQueueManagementService.cs
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules): component-technical-
// specification.md §16 specified IQueueWriter (add items) and IQueueConsumer (claim/complete/
// fail) but never a way to create a queue in the first place, or to list queues/items for a
// management UI - a real gap, not an oversight carried forward deliberately. This interface is
// additive: it does not change IQueueWriter/IQueueConsumer's existing, already-Approved contracts.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;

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
    Task<IReadOnlyList<QueueItemSummary>> ListItemsAsync(Guid queueId, int page, int pageSize);
}
