// File: TaskAlreadyResolvedException.cs
// Mirrors component-technical-specification.md §5's IApprovalTaskService.ResolveAsync exception
// exactly ("Thrown on a double-resolution race; callers should treat this as a benign 'someone
// else already handled it,' not a failure") - see
// Application/Interfaces/IApprovalTaskService.cs's file header for the full mirroring rationale.
// Mapped to HTTP 409 at the Api layer, matching component-technical-specification.md §1's
// IApprovalClient.resolve doc comment: "On 409 (already resolved), surface 'already handled'
// rather than a generic error."

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when an approval task has already been resolved by a prior call.</summary>
public sealed class TaskAlreadyResolvedException : Exception
{
    /// <summary>The task that was already resolved, for logging.</summary>
    public string TaskId { get; }

    /// <summary>
    /// Creates the exception for the given task.
    /// </summary>
    /// <param name="taskId">The approval task that was already resolved.</param>
    public TaskAlreadyResolvedException(string taskId)
        : base($"Approval task '{taskId}' has already been resolved.")
    {
        TaskId = taskId;
    }
}
