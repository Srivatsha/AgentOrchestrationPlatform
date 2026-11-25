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
    /// Reads one task's detail for a specific caller, applying the same visibility rule as
    /// <see cref="GetClosedVisibleToAsync"/>: the caller resolved it, holds the override role, or matches the
    /// task's assignee rule. Tenant scoping is the same as <see cref="GetByIdAsync"/>.
    /// </summary>
    /// <param name="taskId">The task to read.</param>
    /// <param name="userId">The caller.</param>
    /// <returns>
    /// The task's detail, or <see langword="null"/> when it does not exist, belongs to another tenant, or the caller
    /// may not see it - deliberately indistinguishable, so a caller cannot probe for task ids.
    /// </returns>
    Task<ApprovalTaskDetail?> GetByIdVisibleToAsync(ApprovalTaskId taskId, UserId userId);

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

    /// <summary>
    /// One page of the Pending tasks <see cref="GetPendingForAssigneeAsync"/> would list, cut inside the database query
    /// (build-console-pagination): project scope and the assignee rule are part of the query, then the count and the
    /// OFFSET/FETCH page are taken over the same rows.
    /// </summary>
    /// <param name="userId">The candidate assignee.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>The page, newest-created first (task id as the tiebreaker), and the total the caller may resolve.</returns>
    Task<ApprovalTaskPage<ApprovalTaskSummary>> GetPendingForAssigneePageAsync(UserId userId, int page, int pageSize);

    /// <summary>
    /// One page of the "team" pending list: the Pending tasks <see cref="GetPendingForAssigneePageAsync"/> would list, plus every
    /// Pending task whose workflow belongs to a project the caller can reach (whoever it is assigned to). A task whose workflow has
    /// no project is shown only when the caller could resolve it. Cut inside the database query like the other pages.
    /// </summary>
    /// <param name="userId">The caller.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>The page, newest-created first (task id as the tiebreaker), and the total in the team view.</returns>
    Task<ApprovalTaskPage<ApprovalTaskSummary>> GetPendingTeamPageAsync(UserId userId, int page, int pageSize);

    /// <summary>
    /// One page of the closed tasks <see cref="GetClosedVisibleToAsync"/> would list, without its window limit: the
    /// visibility rules are part of the query, then the count and the OFFSET/FETCH page are taken over the same rows.
    /// </summary>
    /// <param name="userId">The caller.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>The page, newest-closed first (task id as the tiebreaker), and the total the caller may see.</returns>
    Task<ApprovalTaskPage<ApprovalTaskDetail>> GetClosedVisibleToPageAsync(UserId userId, int page, int pageSize);
}
