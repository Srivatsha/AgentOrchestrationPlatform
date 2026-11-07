// File: IWorkflowRunReader.cs
// The ISP split component-technical-specification.md §3's SOLID section names explicitly:
// "IWorkflowRunReader and IWorkflowRunDispatcher are separate interfaces; a reporting endpoint
// depends only on the reader." Composes IWorkflowRunRepository's persisted row with a live read
// of the Durable Task Framework's own orchestration state (via IWorkflowRunDispatcher's status
// query member) to reconcile a status this component itself has no other way of learning about,
// since build-agent-runner-executor's orchestrator - the component that would otherwise push
// status updates - does not exist yet (Tier 2.5, not started).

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
    /// 3. Reconcile the observed status onto the persisted row (WorkflowRun.ReconcileObservedStatus);
    ///    if it changed, persist the reconciled row back via IWorkflowRunRepository.UpdateStatusAsync
    ///    - a best-effort write, not required for this read to succeed if it fails.
    /// 4. Map the (possibly just-reconciled) WorkflowRun into a RunSummary and return it.
    /// </remarks>
    Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists a tenant's runs, newest-first, for the Console's Execution section, with every filter
    /// applied server-side. Section 22 (C6) corrects an earlier design choice: this used to return
    /// last-persisted statuses without reconciling, which would make a status filter and live refresh
    /// stale (a run Completed in the engine still read Queued until someone opened it).
    /// </summary>
    /// <param name="tenantId">The tenant to list runs for.</param>
    /// <param name="filter">Project, status, workflow and time-window filters.</param>
    /// <param name="pageSize">Maximum rows to return.</param>
    /// <param name="offset">Simple offset cursor.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <remarks>
    /// Steps:
    /// 1. Find the runs in the filter's scope whose STORED status is not final - at most
    ///    <c>DtfReconcilingWorkflowRunReader.MaxReconcilePerList</c> of them, newest first. Final rows
    ///    never change again, so they cost nothing; active runs are capped per tenant by the quota
    ///    guard, so the cap is not normally reached.
    /// 2. Reconcile each against the engine exactly as a single read does and persist the change.
    /// 3. Only then run the filtered, paged query, so status filters and page contents are
    ///    correct. Cost per call is therefore bounded by the cap, independent of history size.
    /// A scope with more non-final rows than the cap leaves the oldest ones as last stored until
    /// they are individually read.
    /// LIMITATION (by design, for now): freshness is bounded per call as above. A durable, push-updated status
    /// for lists and metrics belongs to build-run-status-sync and is deliberately not built here.
    /// </remarks>
    Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default);
}
