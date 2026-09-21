// File: PromotedGraphNotFoundException.cs
// IWorkflowDefinitionStore.GetPromotedGraphAsync's failure case: the given workflow has never
// been promoted to the requested environment, so there is no registry.WorkflowPromotions row to
// resolve a graph from.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when no version of a workflow has ever been promoted to the requested environment.</summary>
public sealed class PromotedGraphNotFoundException : Exception
{
    /// <summary>Creates the exception naming the workflow/environment pair with no promoted version.</summary>
    /// <param name="workflowId">The workflow that was looked up.</param>
    /// <param name="environment">The environment with no promoted version.</param>
    public PromotedGraphNotFoundException(ValueObjects.WorkflowId workflowId, ValueObjects.EnvironmentName environment)
        : base($"Workflow '{workflowId}' has no promoted version in environment '{environment}'.")
    {
    }
}
