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
/// <param name="BatchId">The author's grouping text of the dispatch that added the item, or null (build-queue-dispatch).</param>
/// <param name="AddedByRunId">The run whose Add to queue step created the item, or null for any other source.</param>
/// <param name="Result">The result the item's successful run declared on its End step, or null; never the run's raw output.</param>
/// <param name="AddedBy">Who added the item: the run (when a step did) and the source (workflow, console, email), from InputMetadata.</param>
/// <param name="InputMetadata">InputMetadata as stored (written once at add: source, run, version, step, batch, row, addedAt, fields), or null for an item from before migration 0076.</param>
/// <param name="AttemptsSummary">AttemptsData.summary: attempts, waitSeconds, handlingSeconds, neededPerson (the full list is in the item detail), or null before the first claim.</param>
/// <param name="Category">The last ended attempt's failure category (Business or System), or null.</param>
/// <param name="ReasonCode">The last ended attempt's reason code, or null.</param>
/// <param name="ErrorMessage">The last ended attempt's plain message (redacted, at most 500 characters), or null.</param>
/// <param name="Output">OutputData as stored: v, outcome, result, fields (and resultError or fieldsError), or null.</param>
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
    int RunAttempts = 0,
    string? BatchId = null,
    Guid? AddedByRunId = null,
    System.Text.Json.JsonElement? Result = null,
    QueueAddedBy? AddedBy = null,
    System.Text.Json.JsonElement? InputMetadata = null,
    System.Text.Json.JsonElement? AttemptsSummary = null,
    string? Category = null,
    string? ReasonCode = null,
    string? ErrorMessage = null,
    System.Text.Json.JsonElement? Output = null);

/// <summary>One item with its full attempts history (the item detail).</summary>
/// <param name="Item">The item as the list shows it.</param>
/// <param name="Attempts">AttemptsData as stored: every attempt (n, run, version, claimed, ended, outcome, category, reason, message, last step, approvals) and the summary; null before the first claim.</param>
/// <param name="Content">The item's SpecificContent as JSON (untrusted data, at most 64 KB), or null when it is empty, not valid JSON or over the cap. Detail only: never in the list or the CSV.</param>
public sealed record QueueItemDetail(QueueItemSummary Item, System.Text.Json.JsonElement? Attempts, System.Text.Json.JsonElement? Content = null);
