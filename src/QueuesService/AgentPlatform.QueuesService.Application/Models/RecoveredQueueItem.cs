// File: RecoveredQueueItem.cs
// One item the stale-claim sweep recovered (build-queue-consumer), reported so the queue worker can audit it. Plain data.

namespace AgentPlatform.QueuesService.Application.Models;

using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>An item the stale-claim sweep put back to New or marked Abandoned.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="QueueId">Its queue.</param>
/// <param name="TenantId">The queue's tenant.</param>
/// <param name="ProjectId">The queue's project, if any.</param>
/// <param name="NewStatus">New (retried automatically) or Abandoned (retries used up).</param>
public sealed record RecoveredQueueItem(Guid ItemId, Guid QueueId, Guid TenantId, Guid? ProjectId, QueueItemStatus NewStatus);
