// File: StudioWorkflowNotFoundException.cs
// Thrown by the Studio comment/audit stores when the workflow is absent OR belongs to another tenant -
// deliberately one exception for both so callers cannot probe other tenants' workflow ids.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The workflow is not visible to the calling tenant.</summary>
public sealed class StudioWorkflowNotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="workflowId">The requested workflow id.</param>
    public StudioWorkflowNotFoundException(Guid workflowId) : base($"Workflow '{workflowId}' was not found.") { }
}
