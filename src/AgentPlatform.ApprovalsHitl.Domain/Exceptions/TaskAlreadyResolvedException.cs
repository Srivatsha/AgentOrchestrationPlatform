// File: TaskAlreadyResolvedException.cs
// The exact exception type component-technical-specification.md §5's IApprovalTaskService.
// ResolveAsync contract names for the double-resolve race: "callers should treat this as a
// benign 'someone else already handled it,' not a failure." Thrown only when the atomic
// conditional update (WHERE Status = 'Pending') affects zero rows because the row already existed
// and was already Resolved - never for a missing/cross-tenant row, which is
// ApprovalTaskNotFoundException instead (see EfApprovalTaskStore.TryResolveAsync for how the two
// are distinguished after the single atomic update statement has already run).

namespace AgentPlatform.ApprovalsHitl.Domain.Exceptions;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// Thrown when <c>ResolveAsync</c> loses the double-resolve race: the task existed and was
/// visible to the caller's tenant, but its <c>Status</c> was already <c>Resolved</c> by the time
/// the conditional update ran.
/// </summary>
public sealed class TaskAlreadyResolvedException : Exception
{
    /// <summary>The task that was already resolved.</summary>
    public ApprovalTaskId TaskId { get; }

    /// <summary>Creates the exception for the given task id.</summary>
    /// <param name="taskId">The task that was already resolved by another caller.</param>
    public TaskAlreadyResolvedException(ApprovalTaskId taskId)
        : base($"Approval task {taskId} was already resolved by another caller.")
    {
        TaskId = taskId;
    }
}
