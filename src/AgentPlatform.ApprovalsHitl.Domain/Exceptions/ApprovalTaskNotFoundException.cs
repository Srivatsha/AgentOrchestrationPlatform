// File: ApprovalTaskNotFoundException.cs
// Thrown both when an ApprovalTaskId genuinely does not exist AND when it belongs to a different
// tenant than the caller's - deliberately the same exception for both, exactly as
// WorkflowNotFoundException does in build-workflow-registry (see that component's
// EfWorkflowDefinitionStore.cs) and for the identical reason: telling an unauthorized caller
// "that belongs to someone else" would leak the task's existence across the tenant boundary this
// chunk exists to enforce.

namespace AgentPlatform.ApprovalsHitl.Domain.Exceptions;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// Thrown when an <see cref="ApprovalTaskId"/> resolves to no row visible to the caller - either
/// because no such row exists, or because it belongs to a different tenant. Both cases are
/// indistinguishable to the caller by design.
/// </summary>
public sealed class ApprovalTaskNotFoundException : Exception
{
    /// <summary>The task identifier that could not be resolved.</summary>
    public ApprovalTaskId TaskId { get; }

    /// <summary>Creates the exception for the given task id.</summary>
    /// <param name="taskId">The task identifier that could not be resolved.</param>
    public ApprovalTaskNotFoundException(ApprovalTaskId taskId)
        : base($"Approval task {taskId} was not found.")
    {
        TaskId = taskId;
    }
}
