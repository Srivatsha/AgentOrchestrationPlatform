// File: QueueItemSummary.cs
// Read-side shape for listing a queue's items - a plain DTO, carrying the status as a readable
// name rather than the raw ref.QueueItemStatusCodes byte, for direct display.

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>One <c>queues.QueueItems</c> row, as returned by <c>IWorkQueueManagementService.ListItemsAsync</c>.</summary>
/// <param name="ItemId">The item's identity.</param>
/// <param name="QueueId">The owning queue.</param>
/// <param name="StatusName">The item's status, as a readable name (New/InProgress/Successful/Failed/Abandoned).</param>
/// <param name="Priority">The item's claim-ordering priority.</param>
/// <param name="Reference">The optional idempotent-add key, if any.</param>
/// <param name="RetryCount">How many times this item has already been failed and retried.</param>
/// <param name="CreatedAt">When the item was added.</param>
/// <param name="StartedAt">When the current (or most recent) claim was taken, if ever.</param>
/// <param name="EndedAt">When this item reached a terminal state, if it has.</param>
/// <param name="ExceptionMessage">The most recent failure's message, if any.</param>
/// <param name="LastRunId">The run of the item's most recent attempt (the Console links to it), or null when no run was ever started for the item (build-queue-consumer).</param>
/// <param name="RunAttempts">How many runs have been started for the item in total (0 when none).</param>
public sealed record QueueItemSummary(
    Guid ItemId,
    Guid QueueId,
    string StatusName,
    int Priority,
    string? Reference,
    int RetryCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    string? ExceptionMessage,
    Guid? LastRunId = null,
    int RunAttempts = 0);
