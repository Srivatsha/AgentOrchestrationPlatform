// File: DispatchModels.cs
// The Application-layer shapes of queue dispatch (build-queue-dispatch): the requests the two Platform API routes hand to IRunQueueDispatchService, the results it answers, the
// scope facts the SQL reader loads, the commands and rows of the store port, and the audit record. Plain records; nothing here holds a secret, and the audit record carries ids,
// counts, flags and codes only (never content, reference, batch id, result or any bound value: threat note QD-C17).

using System.Text.Json;

namespace AgentPlatform.QueuesService.Application.Dispatch;

/// <summary>One "Add to queue" request (already free of tenant, project and run identity: those come from the token and the route).</summary>
/// <param name="QueueId">The queue, as pinned on the step.</param>
/// <param name="ContentJson">The item content as raw JSON text.</param>
/// <param name="Reference">Optional visible reference, unique per queue.</param>
/// <param name="BatchId">Optional grouping text.</param>
/// <param name="NodeKey">The step key, <c>nodeId#visit</c>.</param>
public sealed record AddRunQueueItemRequest(Guid QueueId, string ContentJson, string? Reference, string? BatchId, string NodeKey);

/// <summary>The answer to an add. <see cref="Code"/> is null on success.</summary>
/// <param name="Code">Null on success, else one of <c>QueueDispatchCodes</c>.</param>
/// <param name="ItemId">The item id on success (the existing item's id for a replay of the same key).</param>
/// <param name="Duplicate">True when the same step and iteration had already added exactly this item.</param>
public sealed record AddRunQueueItemResult(string? Code, Guid? ItemId, bool Duplicate)
{
    /// <summary>Gets a value indicating whether the item was added or was an exact replay.</summary>
    public bool Succeeded => Code is null;
}

/// <summary>One "Read queue items" request.</summary>
/// <param name="QueueId">The queue, as pinned on the step.</param>
/// <param name="NodeId">The step's node id (checked against the run's pinned graph).</param>
/// <param name="Status">Optional status name (New, InProgress, Successful, Failed, Abandoned); null for any.</param>
/// <param name="BatchId">Optional batch id filter.</param>
/// <param name="CreatedFrom">Optional inclusive lower bound (UTC).</param>
/// <param name="CreatedTo">Optional exclusive upper bound (UTC).</param>
/// <param name="MaxItems">How many items to return at most.</param>
/// <param name="IncludeContent">Whether each item carries its content.</param>
public sealed record ReadRunQueueItemsRequest(Guid QueueId, string NodeId, string? Status, string? BatchId, DateTime? CreatedFrom, DateTime? CreatedTo, int MaxItems, bool IncludeContent);

/// <summary>One item as the Read queue items step sees it.</summary>
/// <param name="ItemId">The item id.</param>
/// <param name="Reference">The reference, if any.</param>
/// <param name="BatchId">The batch id, if any.</param>
/// <param name="Status">The status name.</param>
/// <param name="RetryCount">How many times the item was retried.</param>
/// <param name="CreatedAt">When it was added (UTC).</param>
/// <param name="StartedAt">When the latest claim began.</param>
/// <param name="EndedAt">When it reached a final state.</param>
/// <param name="Error">The item's already-sanitized failure text.</param>
/// <param name="Result">The saved result (the performer's declared result), or null.</param>
/// <param name="ResultError">RESULT_TOO_LARGE or RESULT_INVALID when the result could not be saved, else null.</param>
/// <param name="Content">The item content, only when requested.</param>
public sealed record RunQueueItemView(
    Guid ItemId,
    string? Reference,
    string? BatchId,
    string Status,
    int RetryCount,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    string? Error,
    JsonElement? Result,
    string? ResultError,
    JsonElement? Content);

/// <summary>The answer to a read. <see cref="Code"/> is null on success.</summary>
/// <param name="Code">Null on success, else one of <c>QueueDispatchCodes</c>.</param>
/// <param name="Items">The items (at most MaxItems), oldest first.</param>
/// <param name="HasMore">True when more items matched than were returned.</param>
public sealed record ReadRunQueueItemsResult(string? Code, IReadOnlyList<RunQueueItemView> Items, bool HasMore)
{
    /// <summary>Gets a value indicating whether the read succeeded.</summary>
    public bool Succeeded => Code is null;
}

/// <summary>One step of the run's pinned workflow graph that names a queue.</summary>
/// <param name="NodeId">The node id.</param>
/// <param name="NodeType">The node type.</param>
/// <param name="QueueIdText">The node's pinned QueueId property text, if any.</param>
public sealed record GraphQueueNode(string NodeId, string NodeType, string? QueueIdText);

/// <summary>What the SQL reader knows about a run and a queue, read fresh and tenant-filtered in every join.</summary>
/// <param name="RunStatus">The run's current status.</param>
/// <param name="RunActive">Whether the run's status is not final.</param>
/// <param name="ProjectId">The project of the run's workflow, if any.</param>
/// <param name="WorkflowId">The run's workflow.</param>
/// <param name="QueueExists">Whether the queue exists in the run's tenant.</param>
/// <param name="QueueProjectId">The queue's project, if any.</param>
/// <param name="Nodes">The pinned version's nodes that are queue steps.</param>
public sealed record RunQueueScope(string RunStatus, bool RunActive, Guid? ProjectId, Guid WorkflowId, bool QueueExists, Guid? QueueProjectId, IReadOnlyList<GraphQueueNode> Nodes);

/// <summary>The insert command of the store.</summary>
public sealed record StoreAddCommand(
    Guid TenantId,
    Guid QueueId,
    Guid RunId,
    string NodeKey,
    string CanonicalContent,
    string? Reference,
    string? BatchId,
    int MaxItemsPerRun,
    int MaxBacklog,
    int MaxDispatchDepth,
    DateTime NowUtc);

/// <summary>The store's answer to an add. <see cref="Code"/> is null on success.</summary>
public sealed record StoreAddResult(string? Code, Guid? ItemId, bool Duplicate);

/// <summary>The read query of the store.</summary>
public sealed record StoreReadQuery(Guid TenantId, Guid QueueId, byte? StatusId, string? BatchId, DateTime? CreatedFrom, DateTime? CreatedTo, int Take, bool IncludeContent);

/// <summary>One stored item row, as the store returns it.</summary>
public sealed record StoredQueueItemRow(
    Guid ItemId,
    string? Reference,
    string? BatchId,
    byte StatusId,
    int RetryCount,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    string? ExceptionMessage,
    string? OutputData,
    string SpecificContent);

/// <summary>The kinds of dispatch audit record.</summary>
public enum DispatchAuditKind
{
    /// <summary>An item was added (required write, inside the insert's transaction).</summary>
    AddGranted,

    /// <summary>An exact replay of an add (best effort).</summary>
    AddDuplicate,

    /// <summary>An add was refused (best effort).</summary>
    AddDenied,

    /// <summary>A read was answered (required write, before the response).</summary>
    ReadGranted,

    /// <summary>A read was refused (best effort).</summary>
    ReadDenied,
}

/// <summary>One audit record. Ids, counts, flags and codes only.</summary>
public sealed record DispatchAuditRecord(
    DispatchAuditKind Kind,
    Guid TenantId,
    Guid? ProjectId,
    Guid? WorkflowId,
    Guid RunId,
    Guid? QueueId,
    Guid? ItemId,
    string? NodeId,
    string? ReasonCode,
    int? Count = null,
    bool? Truncated = null,
    bool? IncludeContent = null,
    string? StatusFilter = null,
    bool? HasBatchFilter = null,
    bool? HasDateFilter = null);
