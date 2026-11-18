// File: IWorkflowRunReader.cs
// The ISP split component-technical-specification.md §3's SOLID section names explicitly:
// "IWorkflowRunReader and IWorkflowRunDispatcher are separate interfaces; a reporting endpoint
// depends only on the reader." Composes IWorkflowRunRepository's persisted row with a live read
// of the Durable Task Framework's own orchestration state (via IWorkflowRunDispatcher's status
// query member). The Runner records every status as it happens (build-run-status-sync); the live
// read here is the single-run safety net for a final status the Runner could not record.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Read-only access to a run's current, DTF-reconciled status - never triggers dispatch.</summary>
public interface IWorkflowRunReader
{
    /// <summary>
    /// Reads a run's current status, reconciled against the live Durable Task Framework
    /// orchestration state.
    /// </summary>
    /// <param name="runId">The run to read.</param>
    /// <param name="tenantId">The tenant the caller is authenticated as.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    /// <returns>The run's current <see cref="RunSummary"/>.</returns>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">Thrown when no run with
    /// <paramref name="runId"/> exists for <paramref name="tenantId"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Read the persisted WorkflowRun row via IWorkflowRunRepository, tenant-scoped; throw
    ///    RunNotFoundException if none exists.
    /// 2. Query the live Durable Task Framework orchestration state for this run's instance id
    ///    via IWorkflowRunDispatcher.GetStatusAsync.
    /// 3. Reconcile the observed status onto the row (WorkflowRun.ReconcileObservedStatus); if it
    ///    changed AND is a final status, persist it via IWorkflowRunRepository.UpdateStatusAsync - a
    ///    best-effort write, not required for this read to succeed if it fails. An unfinished status is
    ///    returned to the caller but not persisted: the Runner owns those writes, and the repository
    ///    refuses to overwrite a final row in any case.
    /// 4. Map the (possibly just-reconciled) WorkflowRun into a RunSummary and return it.
    /// </remarks>
    Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists a tenant's runs, newest-first, for the Console's Execution section, with every filter
    /// applied server-side. The statuses are the stored ones: the Runner records Running, Paused,
    /// Retrying and the final status as they happen (build-run-status-sync), so a list needs no
    /// engine reads.
    /// </summary>
    /// <param name="tenantId">The tenant to list runs for.</param>
    /// <param name="filter">Project, status, workflow and time-window filters.</param>
    /// <param name="pageSize">Maximum rows to return.</param>
    /// <param name="offset">Simple offset cursor.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <remarks>
    /// Steps:
    /// 1. Run the filtered, paged query over execution.RunHistory (tenant-scoped).
    /// 2. Map the rows to summaries. No engine read happens here; a row the Runner could not record a
    ///    final status for is corrected by a single read of that run, or by the repair tool.
    /// </remarks>
    Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default);
}
