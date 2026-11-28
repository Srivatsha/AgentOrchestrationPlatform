// File: IQueueDispatchClient.cs
// The Runner's port onto the Platform API's two queue dispatch routes (build-queue-dispatch, brief D1): POST /internal/v1/runs/{runId}/queue-items and .../read. The Runner never writes
// queues.* tables; the Add to queue and Read queue items steps reach a queue ONLY through this port, whose one implementation calls the Platform API as the agent-runner service
// principal with a tenant-scoped token. The client does not throw for a refusal: it answers a stable code (QueueDispatchCodes) and whether that code is the one transient kind, so the
// executors can classify the failure and never put a value, a body or an exception message into a node failure (threat note QD-C18 and QD-C19).

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>One add request, as the executor builds it from the step's resolved properties.</summary>
/// <param name="QueueId">The queue pinned on the step.</param>
/// <param name="ContentJson">The item content (a JSON object, already checked by the executor).</param>
/// <param name="Reference">Optional reference, or null.</param>
/// <param name="BatchId">Optional batch id, or null.</param>
/// <param name="NodeKey">The step key, <c>nodeId#visit</c>.</param>
/// <param name="FieldsJson">The typed reporting fields as a JSON array of { name, type, value } (already type-checked and redacted by the executor), or null for none.</param>
public sealed record QueueDispatchAddRequest(Guid QueueId, string ContentJson, string? Reference, string? BatchId, string NodeKey, string? FieldsJson = null);

/// <summary>One row of a bulk add, as the executor evaluated and checked it.</summary>
/// <param name="Row">The 1-based position of the row in the list (the server keys idempotency on it).</param>
/// <param name="ContentJson">The row's item content (a JSON object).</param>
/// <param name="Reference">Optional reference, or null.</param>
/// <param name="FieldsJson">The typed reporting fields as a JSON array of { name, type, value }.</param>
public sealed record QueueDispatchBulkItem(int Row, string ContentJson, string? Reference, string FieldsJson);

/// <summary>One bulk add request (every row in one call, all or nothing).</summary>
/// <param name="QueueId">The queue pinned on the step.</param>
/// <param name="NodeKey">The step key, <c>nodeId#visit</c>.</param>
/// <param name="BatchId">Optional batch id, or null.</param>
/// <param name="OnDuplicate">skip or fail.</param>
/// <param name="Items">The rows (1 to 500).</param>
public sealed record QueueDispatchBulkRequest(Guid QueueId, string NodeKey, string? BatchId, string OnDuplicate, IReadOnlyList<QueueDispatchBulkItem> Items);

/// <summary>The answer to a bulk add.</summary>
/// <param name="Code">Null on success, else a stable code.</param>
/// <param name="Transient">True when the failure is worth retrying.</param>
/// <param name="Row">The row position a refusal names, or null.</param>
/// <param name="Field">The field name a refusal names (only when it is safe text), or null.</param>
/// <param name="Rule">The row rule a refusal names, or null.</param>
/// <param name="Added">Rows added (or present, on a replay).</param>
/// <param name="Skipped">Rows skipped for a duplicate reference.</param>
/// <param name="ItemIds">The added or existing item ids in row order.</param>
/// <param name="Duplicate">True when the server recognised an exact replay.</param>
public sealed record QueueDispatchBulkResponse(string? Code, bool Transient, int? Row, string? Field, string? Rule, int Added, int Skipped, IReadOnlyList<Guid> ItemIds, bool Duplicate);

/// <summary>The answer to an add.</summary>
/// <param name="Code">Null on success, else a stable code.</param>
/// <param name="Transient">True when the failure is worth retrying (timeout, 5xx, circuit open).</param>
/// <param name="ItemId">The item id on success.</param>
/// <param name="Duplicate">True when the server recognised an exact replay.</param>
public sealed record QueueDispatchAddResponse(string? Code, bool Transient, Guid? ItemId, bool Duplicate);

/// <summary>One read request.</summary>
/// <param name="QueueId">The queue pinned on the step.</param>
/// <param name="NodeId">The step's node id.</param>
/// <param name="Status">Optional status name, or null for any.</param>
/// <param name="BatchId">Optional batch id filter.</param>
/// <param name="CreatedFrom">Optional inclusive lower bound (UTC).</param>
/// <param name="CreatedTo">Optional exclusive upper bound (UTC).</param>
/// <param name="MaxItems">At most this many items.</param>
/// <param name="IncludeContent">Whether items carry their content.</param>
public sealed record QueueDispatchReadRequest(Guid QueueId, string NodeId, string? Status, string? BatchId, DateTime? CreatedFrom, DateTime? CreatedTo, int MaxItems, bool IncludeContent);

/// <summary>The answer to a read.</summary>
/// <param name="Code">Null on success, else a stable code.</param>
/// <param name="Transient">True when the failure is worth retrying.</param>
/// <param name="HasMore">True when more items matched than were returned.</param>
/// <param name="ItemsJson">The items as a JSON array text, on success.</param>
public sealed record QueueDispatchReadResponse(string? Code, bool Transient, bool HasMore, string? ItemsJson);

/// <summary>Calls the Platform API's queue dispatch routes.</summary>
public interface IQueueDispatchClient
{
    /// <summary>Adds one item (or confirms a replay).</summary>
    /// <param name="tenantId">The run's tenant (the service token is scoped to it).</param>
    /// <param name="runId">The run.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The answer; never throws for a refusal.</returns>
    Task<QueueDispatchAddResponse> AddAsync(Guid tenantId, Guid runId, QueueDispatchAddRequest request, CancellationToken cancellationToken);

    /// <summary>Adds one item per row in one all-or-nothing call (or confirms an exact replay).</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The answer; never throws for a refusal.</returns>
    Task<QueueDispatchBulkResponse> AddBulkAsync(Guid tenantId, Guid runId, QueueDispatchBulkRequest request, CancellationToken cancellationToken);

    /// <summary>Reads items (read only).</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The answer; never throws for a refusal.</returns>
    Task<QueueDispatchReadResponse> ReadAsync(Guid tenantId, Guid runId, QueueDispatchReadRequest request, CancellationToken cancellationToken);
}
