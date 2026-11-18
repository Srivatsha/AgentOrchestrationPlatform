// File: ApprovalAuthorizationException.cs
// Enforces component-technical-specification.md §5's Security checklist item: "Only a task's
// resolved assignee (or a role with override permission) can call ResolveAsync - enforced
// server-side against the assignee record, not the caller's claimed identity alone." Thrown by
// IApprovalAuthorizationService's check, BEFORE the atomic conditional update ever runs, so an
// unauthorized caller's request never touches the row at all (deny-first, matching the platform's
// established deny-by-default posture from build-credential-broker).

namespace AgentPlatform.ApprovalsHitl.Domain.Exceptions;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// Thrown when a caller who is neither the task's resolved assignee nor a holder of the
/// configured override role attempts to resolve it.
/// </summary>
public sealed class ApprovalAuthorizationException : Exception
{
    /// <summary>The task the caller attempted to resolve.</summary>
    public ApprovalTaskId TaskId { get; }

    /// <summary>The caller who was denied.</summary>
    public UserId Resolver { get; }

    /// <summary>Creates the exception for the given task/caller pair.</summary>
    /// <param name="taskId">The task the caller attempted to resolve.</param>
    /// <param name="resolver">The unauthorized caller.</param>
    public ApprovalAuthorizationException(ApprovalTaskId taskId, UserId resolver)
        : base($"User {resolver} is neither the assignee of approval task {taskId} nor a holder of the override role.")
    {
        TaskId = taskId;
        Resolver = resolver;
    }
}
