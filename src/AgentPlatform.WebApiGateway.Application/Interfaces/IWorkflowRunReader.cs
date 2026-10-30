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
    /// Added 2026-10-30: lists a tenant's runs, newest-first, for the Console's run-list view.
    /// Deliberately returns each row's last-persisted status rather than reconciling every row
    /// against live Durable Task Framework state the way GetAsync does for one run - doing that
    /// for a whole page would be N live DTF queries per list request, not worth the cost for an
    /// overview list; a reader who opens a specific run still gets the live-reconciled GetAsync.
    /// </summary>
    /// <param name="tenantId">The tenant to list runs for.</param>
    /// <param name="pageSize">Maximum rows to return.</param>
    /// <param name="offset">Simple offset cursor - see IWorkflowRunRepository.ListAsync's own remarks.</param>
    /// <param name="projectId">Added 2026-10-30 (flat project scoping): optional project filter -
    /// see IWorkflowRunRepository.ListAsync's own remarks.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, int pageSize, int offset, Guid? projectId = null, CancellationToken cancellationToken = default);
}
