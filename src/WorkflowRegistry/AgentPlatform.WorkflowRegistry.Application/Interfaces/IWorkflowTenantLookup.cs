// File: IWorkflowTenantLookup.cs
// Resolves the tenant that owns a workflow for background callers that have no ambient tenant (the trigger scheduler's
// in-process run starter). The tenant of a trigger-fired run is decided here, from the workflow that owns the trigger,
// never from anything a caller or the trigger row asserts. Implemented in Infrastructure/RunTriggering/SqlWorkflowTenantLookup.cs.

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Looks up a workflow's owning tenant without an ambient tenant context.</summary>
public interface IWorkflowTenantLookup
{
    /// <summary>Returns the owning tenant id, or null if the workflow does not exist.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<Guid?> GetTenantIdAsync(Guid workflowId, CancellationToken cancellationToken = default);
}
