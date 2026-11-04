// File: IRunListStore.cs
// The read-side port for the Execution section's run list and run detail header. Kept apart from
// IWorkflowRunRepository (the write/reconcile port) on purpose - the list needs joins across the
// registry and projects schemas and server-side filters, none of which the write path should know.
// Every query is tenant-scoped explicitly, because the joined tables are not all behind the
// Gateway's tenant query filter.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One row of the run list, with the names a table should lead with instead of GUIDs.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Status">The status currently stored (the reader reconciles non-final rows before listing).</param>
/// <param name="WorkflowVersionId">The version the run executed.</param>
/// <param name="StartedAt">When the run started, if it has.</param>
/// <param name="CompletedAt">When it finished, if it has.</param>
/// <param name="Details">Workflow name, version number, project, trigger, re-run source and the cancellation-requested fact.</param>
public sealed record RunListRow(RunId RunId, RunStatus Status, WorkflowVersionId WorkflowVersionId, DateTime? StartedAt, DateTime? CompletedAt, RunDetails Details);

/// <summary>Reads run rows with their names, filters and the cancellation-requested fact.</summary>
public interface IRunListStore
{
    /// <summary>Lists runs newest first, applying every filter in the query.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="pageSize">Rows per page (already clamped by the caller).</param>
    /// <param name="offset">Rows to skip.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The page.</returns>
    Task<IReadOnlyList<RunListRow>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default);

    /// <summary>Lists the ids of runs in the filter's scope whose stored status is not final.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="filter">The scope (the status filter is ignored: the point is to find stale rows).</param>
    /// <param name="max">The most ids to return, newest first. This bounds the reconcile cost of one list call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Up to <paramref name="max"/> non-final run ids.</returns>
    Task<IReadOnlyList<RunId>> ListNonTerminalRunIdsAsync(TenantId tenantId, RunListFilter filter, int max, CancellationToken cancellationToken = default);

    /// <summary>Reads one run's details (including its input), tenant-scoped.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details, or null when the run does not exist for this tenant.</returns>
    Task<RunDetails?> GetDetailsAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);
}
