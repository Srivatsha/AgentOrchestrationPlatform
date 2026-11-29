// File: IRunQueueDispatch.cs
// The ports of queue dispatch (build-queue-dispatch): the service the two internal Platform API routes call, the SQL reader that loads the run/queue scope, the store that inserts and
// reads under the caps, and the audit port the host implements over the shared audit writer. Four small interfaces in one file because they are one feature; each has one
// implementation. Tenant is always an explicit argument taken from the validated service token by the route (never a body value).

using AgentPlatform.QueuesService.Application.Dispatch;

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Adds items to, and reads items of, a queue on behalf of an active run's own step.</summary>
public interface IRunQueueDispatchService
{
    /// <summary>Adds one item, or confirms an exact replay.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="runId">The run named in the route.</param>
    /// <param name="request">The add request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; a code on any refusal (the route maps <c>QUEUE_NOT_FOUND</c> to one identical 404).</returns>
    Task<AddRunQueueItemResult> AddAsync(Guid tenantId, Guid runId, AddRunQueueItemRequest request, CancellationToken cancellationToken);

    /// <summary>Adds one item per row of a list in ONE transaction (all rows or none), or confirms an exact replay.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="runId">The run named in the route.</param>
    /// <param name="request">The bulk request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; a code on any refusal (the route maps <c>QUEUE_NOT_FOUND</c> to one identical 404).</returns>
    Task<AddBulkQueueItemsResult> AddBulkAsync(Guid tenantId, Guid runId, AddBulkQueueItemsRequest request, CancellationToken cancellationToken);

    /// <summary>Reads items without changing any.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="runId">The run named in the route.</param>
    /// <param name="request">The read request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; a code on any refusal.</returns>
    Task<ReadRunQueueItemsResult> ReadAsync(Guid tenantId, Guid runId, ReadRunQueueItemsRequest request, CancellationToken cancellationToken);
}

/// <summary>Loads the facts that decide whether a run may use a queue. Every read is fresh (never cached) and filtered by tenant in every join.</summary>
public interface IRunQueueScopeReader
{
    /// <summary>Loads the run's status, project and pinned graph and the queue's project.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="queueId">The queue.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The scope, or null when the run does not exist for the tenant.</returns>
    Task<RunQueueScope?> LoadAsync(Guid tenantId, Guid runId, Guid queueId, CancellationToken cancellationToken);
}

/// <summary>The only writer of run-added queue items (and the reader of them for a run's step).</summary>
public interface IRunQueueDispatchStore
{
    /// <summary>Inserts one item (or finds the replay) under the caps, in one transaction, and calls <paramref name="beforeCommit"/> before committing a new row.</summary>
    /// <param name="command">The command.</param>
    /// <param name="beforeCommit">Writes the required audit record; when it throws the insert is rolled back.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; a code on any refusal.</returns>
    Task<StoreAddResult> AddAsync(StoreAddCommand command, Func<Guid, CancellationToken, Task> beforeCommit, CancellationToken cancellationToken);

    /// <summary>Inserts every row of a bulk add (or finds the replay) under the caps, in ONE transaction, and calls <paramref name="beforeCommit"/> once before committing.</summary>
    /// <param name="command">The command.</param>
    /// <param name="beforeCommit">Writes the single required audit record; when it throws the whole insert is rolled back.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; a code on any refusal (nothing added).</returns>
    Task<StoreBulkResult> AddBulkAsync(StoreBulkCommand command, Func<StoreBulkResult, CancellationToken, Task> beforeCommit, CancellationToken cancellationToken);

    /// <summary>Selects items of a queue (read only).</summary>
    /// <param name="query">The query.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Up to <c>Take</c> rows, oldest first.</returns>
    Task<IReadOnlyList<StoredQueueItemRow>> ReadAsync(StoreReadQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Confirms that a run's project exists in the acting tenant. Deliberately NOT <see cref="IProjectValidator"/>: that port also asks whether the CALLER is a member of the project,
/// which is a question about a person, and a queue dispatch call has no person (the caller is the Runner's service principal acting for a run, and the project comes from the run
/// itself). The host implements this over the tenant-filtered IProjectReader only; IProjectAccessPolicy is not used on this path.
/// </summary>
public interface IRunProjectValidator
{
    /// <summary>Reports whether the project exists in the ambient (token) tenant; a foreign project is indistinguishable from a missing one.</summary>
    /// <param name="projectId">The project of the run's workflow.</param>
    /// <returns>True when the project exists for the tenant.</returns>
    Task<bool> ProjectExistsAsync(Guid projectId);
}

/// <summary>Writes the dispatch audit records.</summary>
public interface IQueueDispatchAudit
{
    /// <summary>Writes one record. AddGranted and ReadGranted are required (a failure propagates); the others are best effort (a failure is logged and swallowed).</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RecordAsync(DispatchAuditRecord record, CancellationToken cancellationToken);
}

/// <summary>The secrets-only redaction filter for queue item data (emails kept, secrets masked), as the dispatch service sees it; failure text uses the full filter elsewhere (the host implements this over the Observability secrets-only filter; Application cannot reference another component).</summary>
public interface IQueueTextRedactor
{
    /// <summary>Returns the text with secrets and sensitive patterns replaced by placeholders.</summary>
    /// <param name="text">The raw text.</param>
    /// <returns>The redacted text.</returns>
    string Redact(string text);
}
