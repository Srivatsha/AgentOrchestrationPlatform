// File: WorkflowNotPromotedException.cs
// The literal exception named in component-technical-specification.md §3's
// IWorkflowRunService.StartRunAsync doc comment: "Thrown if the requested version isn't promoted
// to the calling tenant's environment." Raised by IPromotedWorkflowVersionResolver when the real
// AgentPlatform.WorkflowRegistry.Application.IWorkflowVersionReader.GetPromotedGraphAsync call
// throws WorkflowNotFoundException or PromotedGraphNotFoundException - both collapse to this one
// Domain exception here, since from this component's caller's perspective both mean the same
// thing: "there is nothing promoted for this workflow in this environment right now."

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>
/// Thrown when a run is requested for a workflow that has no version promoted to the environment
/// this API instance serves.
/// </summary>
public sealed class WorkflowNotPromotedException : Exception
{
    /// <summary>The workflow id that has no promoted version, for logging.</summary>
    public string WorkflowId { get; }

    /// <summary>The environment this API instance serves, for logging.</summary>
    public string Environment { get; }

    /// <summary>
    /// Creates the exception for the given workflow/environment pair.
    /// </summary>
    /// <param name="workflowId">The workflow that has no promoted version.</param>
    /// <param name="environment">The environment this API instance serves.</param>
    public WorkflowNotPromotedException(string workflowId, string environment)
        : base($"Workflow '{workflowId}' has no version promoted to environment '{environment}'.")
    {
        WorkflowId = workflowId;
        Environment = environment;
    }
}
