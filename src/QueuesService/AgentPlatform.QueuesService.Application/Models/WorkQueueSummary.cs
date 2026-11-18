// File: WorkQueueSummary.cs
// Read-side shape for listing queues - a plain DTO, never the EF-mapped WorkQueueRecord (which
// stays in Infrastructure, per the Project structure convention).

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>One <c>queues.WorkQueues</c> row, as returned by <c>IWorkQueueManagementService.ListQueuesAsync</c>.</summary>
/// <param name="QueueId">The queue's identity.</param>
/// <param name="Name">The queue's display name.</param>
/// <param name="ProjectId">The optional owning project, if scoped to one.</param>
/// <param name="MaxRetries">How many times an item may be retried before moving to Failed.</param>
/// <param name="CreatedAt">When the queue was created.</param>
/// <param name="NewCount">How many items currently sit in <c>New</c>.</param>
/// <param name="InProgressCount">How many items are currently claimed and being processed.</param>
/// <param name="SuccessfulCount">How many items have completed successfully.</param>
/// <param name="FailedCount">How many items have exhausted their retries.</param>
/// <param name="AbandonedCount">How many items the stale-claim sweep abandoned; they wait for a manual re-queue (defaults to 0 for older callers).</param>
public sealed record WorkQueueSummary(
    Guid QueueId,
    string Name,
    Guid? ProjectId,
    int MaxRetries,
    DateTimeOffset CreatedAt,
    int NewCount,
    int InProgressCount,
    int SuccessfulCount,
    int FailedCount,
    int AbandonedCount = 0);
