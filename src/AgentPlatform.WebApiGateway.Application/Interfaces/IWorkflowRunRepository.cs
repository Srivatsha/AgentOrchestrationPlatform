// File: IWorkflowRunRepository.cs
// Persistence port for execution.RunHistory (this chunk's own owned table, per
// component-technical-specification.md §14). Kept separate from IWorkflowRunReader (this folder)
// per the ISP split component-technical-specification.md §3's SOLID section names explicitly:
// "IWorkflowRunReader and IWorkflowRunDispatcher are separate interfaces" - this repository is a
// third, lower-level seam beneath IWorkflowRunReader, letting WorkflowRunService depend on raw
// persistence separately from the DTF-reconciling read path.

using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Persistence for <see cref="WorkflowRun"/> rows (<c>execution.RunHistory</c>).</summary>
public interface IWorkflowRunRepository
{
    /// <summary>
    /// Inserts a freshly constructed run (expected to be in <c>Queued</c> status) and its input
    /// payload.
    /// </summary>
    /// <param name="run">The run to persist. Must be newly constructed, not yet inserted.</param>
    /// <param name="inputPayloadJson">The run's input payload, persisted to <c>execution.RunInputs</c>.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    Task InsertAsync(WorkflowRun run, string inputPayloadJson, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a run by id, scoped to the given tenant.
    /// </summary>
    /// <param name="runId">The run to read.</param>
    /// <param name="tenantId">The tenant the caller is authenticated as - a run belonging to a
    /// different tenant is indistinguishable from one that does not exist (returns null in both
    /// cases), never leaking cross-tenant existence.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>The matching <see cref="WorkflowRun"/>, or null if none exists for this tenant.</returns>
    Task<WorkflowRun?> GetByIdAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists a reconciled status (and, once terminal, the output payload) back onto an
    /// existing run row.
    /// </summary>
    /// <param name="run">The run, with <see cref="WorkflowRun.ReconcileObservedStatus"/> already applied.</param>
    /// <param name="outputPayloadJson">The run's output payload, if it just completed; otherwise null.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying write.</param>
    Task UpdateStatusAsync(WorkflowRun run, string? outputPayloadJson, CancellationToken cancellationToken = default);

    /// <summary>
    /// Counts a tenant's currently active (non-terminal) runs, for <see cref="IRunQuotaGuard"/>
    /// to evaluate against <c>tenancy.TenantQuotas.MaxActiveRuns</c>.
    /// </summary>
    /// <param name="tenantId">The tenant to count active runs for.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>The count of runs whose status is not one of Completed/Failed/Cancelled.</returns>
    Task<int> CountActiveRunsAsync(TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the ids of a tenant's currently active (non-terminal) runs, so <see cref="IRunQuotaGuard"/>
    /// can re-check them against the engine before refusing a run: a persisted status only moves
    /// when someone reads the run, so a run nobody reads (a scheduled or webhook firing) would
    /// otherwise hold its quota slot forever.
    /// </summary>
    /// <param name="tenantId">The tenant to list active runs for.</param>
    /// <param name="limit">Most ids to return, so one refused start has a bounded cost.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>Ids of runs <see cref="CountActiveRunsAsync"/> counts, those never observed running
    /// first, since an unread finished run is what this exists to find.</returns>
    Task<IReadOnlyList<RunId>> ListActiveRunIdsAsync(TenantId tenantId, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Added 2026-10-30: lists a tenant's runs, newest-first, for the Console's run-list view.
    /// Not part of component-technical-specification.md §3's original scope (that chunk's own
    /// Depends-on line explicitly authorized Console to start against a stub for this exact gap);
    /// added once the Console's actual run-list page needed real data instead of MSW mocks.
    /// </summary>
    /// <param name="tenantId">The tenant to list runs for.</param>
    /// <param name="pageSize">Maximum rows to return.</param>
    /// <param name="offset">Rows to skip - a simple offset cursor, adequate for this list's scale and not worth a keyset-pagination scheme.</param>
    /// <param name="projectId">Added 2026-10-30 (flat project scoping): when given, narrows the
    /// list to runs of workflows belonging to this project (resolved via
    /// registry.WorkflowVersions/WorkflowDefinitions); when null, unfiltered, exactly the prior
    /// behavior.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>Up to <paramref name="pageSize"/> runs, ordered by StartedAt descending (a run that
    /// has not yet started sorts first, as the most immediately relevant to an operator).</returns>
    /// <summary>
    /// Atomically moves a Queued run to Dispatched, unless a cancellation request already exists
    /// for it. The one statement that arbitrates the race between a starter about to dispatch and a
    /// canceller (exactly one of them wins the Queued row).
    /// </summary>
    /// <param name="runId">The run about to be handed to the task hub.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> when the caller may dispatch; <see langword="false"/> when the run was cancelled first.</returns>
    Task<bool> TryClaimForDispatchAsync(RunId runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically moves a still-Queued run to Cancelled (it has no orchestration instance to signal).
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="atUtc">Recorded as CompletedAt.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> when this call cancelled it; <see langword="false"/> when the run had already been claimed for dispatch.</returns>
    Task<bool> TryCancelQueuedAsync(RunId runId, DateTime atUtc, CancellationToken cancellationToken = default);

    /// <summary>Records a cancellation request; a repeat is a no-op.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="requestedBy">The validated caller.</param>
    /// <param name="reason">Optional free text, at most 500 characters.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> when a new request was recorded; <see langword="false"/> when one already existed.</returns>
    Task<bool> RecordCancellationRequestAsync(RunId runId, UserId requestedBy, string? reason, CancellationToken cancellationToken = default);

    /// <summary>Whether a cancellation request exists for the run.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns><see langword="true"/> when one is recorded.</returns>
    Task<bool> IsCancellationRequestedAsync(RunId runId, CancellationToken cancellationToken = default);

    /// <summary>Reads the input payload stored for a run (execution.RunInputs), tenant-scoped.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The stored JSON, or null when the run or its input does not exist for this tenant.</returns>
    Task<string?> GetInputPayloadAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);
}
