// File: ISubWorkflowVersionResolver.cs
// DIP seam used by the sub-workflow node: "which version of workflow X is promoted right now, for
// this tenant?" Real I/O against the Registry, so it is only ever called from a DTF activity
// (ResolveSubWorkflowActivity), never from the orchestrator body - the activity's recorded result
// is what replay uses, so a promotion happening mid-run cannot change an in-flight run's path.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Resolves a target workflow id to its currently promoted version id, scoped to one tenant.</summary>
public interface ISubWorkflowVersionResolver
{
    /// <summary>
    /// Returns the promoted version id of <paramref name="targetWorkflowId"/> in the runner's served
    /// environment, or <c>null</c> when the workflow does not exist, belongs to a different tenant or
    /// project than the caller, is deleted, or has nothing promoted. Same project because the call
    /// binds to whatever is promoted when it runs, so another project's promotion would otherwise
    /// change what this project's approved runs do, with nobody here reviewing it.
    /// </summary>
    /// <param name="tenantId">The calling run's tenant - the lookup is tenant-scoped (OWASP A01) so one tenant can never invoke another tenant's workflow by guessing its id.</param>
    /// <param name="callerWorkflowId">The calling workflow, whose project the target must share. No project matches only no project.</param>
    /// <param name="targetWorkflowId">The workflow definition to call.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<Guid?> ResolvePromotedVersionAsync(Guid tenantId, Guid callerWorkflowId, Guid targetWorkflowId, CancellationToken cancellationToken);
}
