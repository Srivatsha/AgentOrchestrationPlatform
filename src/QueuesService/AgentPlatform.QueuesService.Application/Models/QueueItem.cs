// File: QueueItem.cs
// The read-side shape IQueueConsumer.ClaimNextAsync (component-technical-specification.md §16)
// hands back to a successful claim - a plain DTO, not the EF-mapped QueueItemRecord (that type
// lives in Infrastructure and is never exposed outside it, per the Project structure convention).

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>One claimed <c>queues.QueueItems</c> row, as returned by <c>IQueueConsumer.ClaimNextAsync</c>.</summary>
/// <param name="ItemId">The claimed item's identity.</param>
/// <param name="QueueId">The owning queue.</param>
/// <param name="Priority">The item's priority, as supplied at <c>AddItemAsync</c> time.</param>
/// <param name="SpecificContentJson">The validated JSON payload the consumer is meant to process.</param>
/// <param name="Reference">The optional idempotent-add key the item was created with, if any.</param>
/// <param name="RetryCount">How many times this item has already been failed and retried.</param>
/// <param name="ProcessedByConsumerId">The consumer id that now holds this item's claim - the
/// caller's own <c>consumerId</c>, echoed back for convenience.</param>
/// <param name="CreatedAt">When the item was originally added.</param>
/// <param name="StartedAt">When this claim was taken.</param>
/// <param name="DueDate">The optional caller-supplied due date, if any.</param>
public sealed record QueueItem(
    Guid ItemId,
    Guid QueueId,
    int Priority,
    string SpecificContentJson,
    string? Reference,
    int RetryCount,
    Guid ProcessedByConsumerId,
    DateTimeOffset CreatedAt,
    DateTimeOffset StartedAt,
    DateTimeOffset? DueDate,
    string? BatchId = null,
    Guid? AddedByRunId = null);
