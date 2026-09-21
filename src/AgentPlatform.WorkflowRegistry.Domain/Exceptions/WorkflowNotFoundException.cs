// File: WorkflowNotFoundException.cs
// Thrown for both "genuinely does not exist" and "exists but belongs to a different tenant" -
// deliberately not distinguished (see WorkflowRegistryDbContext.cs's file header on tenant
// isolation for child tables): revealing that a workflow id exists under a tenant a caller
// cannot see would itself be a cross-tenant information leak.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a requested <see cref="ValueObjects.WorkflowId"/> does not resolve to a
/// workflow visible to the current tenant.</summary>
public sealed class WorkflowNotFoundException : Exception
{
    /// <summary>Creates the exception naming the workflow id that could not be resolved.</summary>
    /// <param name="workflowId">The id that was looked up.</param>
    public WorkflowNotFoundException(ValueObjects.WorkflowId workflowId)
        : base($"No workflow with id '{workflowId}' was found.")
    {
    }
}
