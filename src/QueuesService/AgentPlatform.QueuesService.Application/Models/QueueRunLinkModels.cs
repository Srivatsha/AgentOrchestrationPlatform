// File: QueueRunLinkModels.cs
// Plain read shapes of the item-to-run link (queues.QueueItemRuns joined to the item, its queue and the run's recorded status). No behavior.

namespace AgentPlatform.QueuesService.Application.Models;

/// <summary>An InProgress queue item whose current run has finished.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="QueueId">The item's queue.</param>
/// <param name="TenantId">The queue's tenant (from the queue row, never from the item).</param>
/// <param name="ProjectId">The queue's project, if any.</param>
/// <param name="TriggerId">The Queue trigger that claimed the item and started the run.</param>
/// <param name="WorkflowId">The trigger's workflow.</param>
/// <param name="Attempt">The attempt this run was.</param>
/// <param name="RunId">The run.</param>
/// <param name="RunStatus">Completed, Failed or Cancelled, as the Runner recorded it.</param>
/// <param name="OutputPayloadJson">The recorded run output, if any (for a failing terminal node: Succeeded=false and a summary).</param>
/// <param name="ErrorCategory">execution.RunOutputs.ErrorCategory, if recorded.</param>
/// <param name="ErrorDetail">execution.RunOutputs.ErrorDetail, if recorded.</param>
/// <param name="ClaimedAtUtc">The claim's time (the link's ClaimedAt = the item's StartedAt); every write of the outcome is tied to it.</param>
public sealed record FinishedItemRun(
    Guid ItemId,
    Guid QueueId,
    Guid TenantId,
    Guid? ProjectId,
    Guid TriggerId,
    Guid WorkflowId,
    int Attempt,
    Guid RunId,
    string RunStatus,
    string? OutputPayloadJson,
    string? ErrorCategory,
    string? ErrorDetail,
    DateTime ClaimedAtUtc);

/// <summary>An InProgress queue item whose run is still active and old enough to ask the engine about.</summary>
/// <param name="RunId">The run.</param>
/// <param name="TenantId">The queue's tenant.</param>
/// <param name="StoredStatus">The status execution.RunHistory shows (Queued, Dispatched, Running, Paused or Retrying).</param>
/// <param name="StartedAtUtc">When the link was written.</param>
public sealed record ActiveItemRun(Guid RunId, Guid TenantId, string StoredStatus, DateTime StartedAtUtc);
