// File: IPromotedWorkflowVersionResolver.cs
// Backs StartRunAsync's Step 1 ("Load the workflow version's promotion record; reject if not
// promoted to the environment this API instance serves"). Deliberately its own port, separate
// from IWorkflowRunRepository/IWorkflowRunDispatcher, because its Infrastructure implementation
// is the one place this component calls into the REAL, already-Approved
// AgentPlatform.WorkflowRegistry.Application.IWorkflowVersionReader - per this chunk's dispatch
// brief ("reference its real IWorkflowDefinitionStore/IPromotionService, don't reimplement") -
// rather than re-deriving promotion logic locally. See
// Infrastructure/Persistence/EfPromotedWorkflowVersionResolver.cs's own file header for why a
// second, narrow, read-only query against registry.WorkflowPromotions is also needed: the real
// IWorkflowVersionReader.GetPromotedGraphAsync returns the graph document itself (which carries
// no WorkflowVersionId), not the promoted version's identifier this component needs to populate
// execution.RunHistory.WorkflowVersionId's NOT NULL foreign key.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Resolves the promoted workflow version id a run should execute, validating promotion status.</summary>
public interface IPromotedWorkflowVersionResolver
{
    /// <summary>
    /// Resolves the currently promoted version of the given workflow for the given environment.
    /// </summary>
    /// <param name="workflowId">The workflow to resolve.</param>
    /// <param name="environment">The environment this API instance serves.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    /// <returns>The promoted version's identifier.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotPromotedException">Thrown when
    /// <paramref name="workflowId"/> has no version promoted to <paramref name="environment"/>,
    /// or does not exist at all.</exception>
    Task<WorkflowVersionId> ResolvePromotedVersionAsync(WorkflowId workflowId, EnvironmentName environment, CancellationToken cancellationToken = default);
}
