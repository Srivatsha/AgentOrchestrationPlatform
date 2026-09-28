// File: IWorkflowRunService.cs
// The literal contract from component-technical-specification.md §3's Core contracts block,
// unchanged in signature. Implemented in Services/WorkflowRunService.cs, which composes this
// file's sibling ports (IPromotedWorkflowVersionResolver, IRunQuotaGuard, IWorkflowRunRepository,
// IWorkflowRunDispatcher, IWorkflowRunReader) rather than doing any of that work itself - SRP per
// §3's own SOLID section ("controllers translate HTTP <-> application calls only;
// IWorkflowRunService holds the actual orchestration-triggering logic").

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>
/// Application-layer contract for triggering and reading workflow runs. Consumed by
/// RunsController; implemented by an infrastructure-composing service that talks to the Workflow
/// Registry and the Durable Task Framework client.
/// </summary>
public interface IWorkflowRunService
{
    /// <summary>
    /// Validates and enqueues a new run of a published workflow version.
    /// </summary>
    /// <param name="request">Workflow ID, version, and input payload.</param>
    /// <param name="tenantId">Resolved from the caller's claims - never taken from the request body.</param>
    /// <returns>The new run's ID in <c>Queued</c> state.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotPromotedException">
    /// Thrown if the requested version isn't promoted to the calling tenant's environment.
    /// </exception>
    /// <exception cref="Domain.Exceptions.RunQuotaExceededException">
    /// Thrown if the tenant's active-run quota is already exhausted.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Load the workflow version's promotion record; reject if not
    ///    promoted to the environment this API instance serves.
    /// 2. Check the tenant's active-run quota via IMultiTenancyQuota;
    ///    reject with 429 if exceeded.
    /// 3. Persist a RunHistory row in state "Queued" with a new RunId.
    /// 4. Schedule a new Durable Task Framework orchestration instance keyed by RunId (this
    ///    chunk's chat decision: no message bus, the DTF client is called directly - see
    ///    IWorkflowRunDispatcher's own file header for the by-name scheduling contract this hands
    ///    forward to build-agent-runner-executor).
    /// 5. Return the RunId immediately; dispatch is fire-and-forget from
    ///    the caller's perspective - the Console polls run status separately.
    /// </remarks>
    Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId);

    /// <summary>Reads current status and metadata for a run, tenant-scoped.</summary>
    /// <param name="runId">The run to read.</param>
    /// <param name="tenantId">Resolved from the caller's claims - a run belonging to a different
    /// tenant is reported as <see cref="Domain.Exceptions.RunNotFoundException"/>, identically to
    /// a run that does not exist at all.</param>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">
    /// Thrown when no run with <paramref name="runId"/> exists for <paramref name="tenantId"/>.
    /// </exception>
    Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId);
}
