// File: WorkflowVersionNotFoundException.cs
// See WorkflowNotFoundException.cs for why tenant-mismatch and true absence are not distinguished.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a requested <see cref="ValueObjects.WorkflowVersionId"/> does not resolve
/// to a version visible to the current tenant.</summary>
public sealed class WorkflowVersionNotFoundException : Exception
{
    /// <summary>Creates the exception naming the version id that could not be resolved.</summary>
    /// <param name="versionId">The id that was looked up.</param>
    public WorkflowVersionNotFoundException(ValueObjects.WorkflowVersionId versionId)
        : base($"No workflow version with id '{versionId}' was found.")
    {
    }
}
