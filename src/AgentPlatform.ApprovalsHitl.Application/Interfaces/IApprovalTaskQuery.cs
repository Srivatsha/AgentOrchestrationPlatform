// File: IApprovalTaskQuery.cs
// The ISP split component-technical-specification.md §5 names explicitly: "IApprovalTaskResolver
// (used by the resolve endpoint) is separate from IApprovalTaskQuery (used by dashboards) - the
// read path never depends on resolution logic." IApprovalTaskService already plays the
// "resolver" role for ResolveAsync; this interface is the dashboard/inbox read path
// build-web-api-gateway's Console task inbox calls through, kept dependency-free of any mutation
// method so a read-only caller's compile-time surface can never accidentally invoke ResolveAsync.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Read-only access to approval tasks, for dashboards and task inboxes.</summary>
public interface IApprovalTaskQuery
{
    /// <summary>
    /// Reads one task's full detail, tenant-checked against the caller's ambient tenant.
    /// </summary>
    /// <param name="taskId">The task to read.</param>
    /// <returns>The task's detail, or <see langword="null"/> if it does not exist or belongs to a different tenant.</returns>
    Task<ApprovalTaskDetail?> GetByIdAsync(ApprovalTaskId taskId);

    /// <summary>
    /// Lists every Pending task assignable to the given user within the caller's ambient tenant -
    /// either because the task names them directly, or because it names a role they hold.
    /// </summary>
    /// <param name="userId">The candidate assignee.</param>
    /// <returns>Every matching Pending task, newest-created first.</returns>
    Task<IReadOnlyList<ApprovalTaskSummary>> GetPendingForAssigneeAsync(UserId userId);

    /// <summary>
    /// Lists tasks that are no longer pending (Resolved or Cancelled) which the caller may see: the
    /// task's own rule matches them, they hold the override role, or they resolved it themselves.
    /// </summary>
    /// <param name="userId">The caller.</param>
    /// <param name="limit">Most rows to return (clamped to 1..200).</param>
    /// <returns>Newest-closed first.</returns>
    Task<IReadOnlyList<ApprovalTaskDetail>> GetClosedVisibleToAsync(UserId userId, int limit);
}
