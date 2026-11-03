// File: WorkflowLayoutWorkflowNotFoundException.cs
// Thrown by IWorkflowLayoutStore.PutAsync when the target workflow does not exist for the calling
// tenant. Same exception for "absent" and "belongs to another tenant" so a caller cannot probe for
// other tenants' workflow ids (the existence-hiding convention ChatSessionNotFoundException uses).

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when a layout is saved for a workflow that is not visible to the calling tenant.</summary>
public sealed class WorkflowLayoutWorkflowNotFoundException : Exception
{
    /// <summary>The workflow id that could not be found, for logging.</summary>
    public Guid WorkflowId { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="workflowId">The requested workflow id.</param>
    public WorkflowLayoutWorkflowNotFoundException(Guid workflowId)
        : base($"Workflow '{workflowId}' was not found.")
    {
        WorkflowId = workflowId;
    }
}
