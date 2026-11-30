// File: IApprovalTaskService.cs
// The Gateway's port to the Approvals service (component-technical-specification.md sections 3, 5
// and 22). It started life as a mirror of build-approvals-hitl's interface with a placeholder
// implementation that always failed; section 22 replaced the placeholder with a real HTTP
// implementation (Infrastructure/ExternalServices/HttpApprovalTaskService.cs) that FORWARDS THE
// CALLER'S OWN TOKEN to the Approvals API. Who may resolve a task is therefore decided by the
// Approvals service from the validated token - this Gateway never sends, and never trusts, a
// resolver id of its own.
//
// ResolveAsync keeps the exact signature fixed in section 5. Its resolver argument identifies the
// caller for logging only; the Approvals API reads the resolver from the forwarded token.

using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Which approval tasks a list asks for.</summary>
public enum ApprovalListState
{
    /// <summary>Tasks still waiting for a decision.</summary>
    Pending,

    /// <summary>Tasks already closed: resolved, or cancelled with their run.</summary>
    Closed,

    /// <summary>
    /// The "team" view of pending tasks (scope=team): the tasks the caller may resolve plus every pending task of a workflow in a
    /// project the caller can reach, whoever it is assigned to. Read-only for the tasks the caller is not an assignee of.
    /// </summary>
    PendingTeam,
}

/// <summary>The SLA window an approval list or count is narrowed to.</summary>
public enum ApprovalSlaWindow
{
    /// <summary>No SLA narrowing.</summary>
    None = 0,

    /// <summary>Pending tasks whose SLA deadline has passed.</summary>
    Overdue = 1,

    /// <summary>Pending tasks still within SLA whose deadline is within the next 24 hours.</summary>
    DueSoon = 2,
}

/// <summary>Optional narrowing of an approval list or count: one project, an SLA window, and (closed list) a decided-since instant.</summary>
/// <param name="ProjectId">Only tasks of workflows in this project; the caller's project access still applies.</param>
/// <param name="Sla">SLA window for pending lists.</param>
/// <param name="DecidedSince">For the closed list: only Resolved tasks decided at or after this UTC instant.</param>
public sealed record ApprovalListFilterSpec(Guid? ProjectId = null, ApprovalSlaWindow Sla = ApprovalSlaWindow.None, DateTime? DecidedSince = null);

/// <summary>One page of visible task ids plus the total the caller may see in that list (build-console-pagination).</summary>
/// <param name="Ids">The ids of the requested page, in list order.</param>
/// <param name="TotalCount">How many tasks the caller may see in this list across all pages.</param>
public sealed record ApprovalTaskIdPage(IReadOnlyList<Guid> Ids, int TotalCount);

/// <summary>Resolves and lists approval tasks through the Approvals service, as the caller.</summary>
public interface IApprovalTaskService
{
    /// <summary>Resolves a pending task as the caller.</summary>
    /// <param name="taskId">The task.</param>
    /// <param name="decision">Approved or Rejected.</param>
    /// <param name="resolver">The caller (for logging; the Approvals API reads the resolver from the forwarded token).</param>
    /// <param name="comment">Optional comment.</param>
    /// <exception cref="Domain.Exceptions.TaskAlreadyResolvedException">The Approvals API answered 409: someone else already handled it.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalNotPermittedException">The Approvals API answered 403.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalTaskNotFoundException">The Approvals API answered 404.</exception>
    /// <exception cref="Domain.Exceptions.ApprovalsServiceUnavailableException">The Approvals API could not be reached or failed.</exception>
    Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment);

    /// <summary>Lists the ids of tasks the caller may see, in the order the Approvals service returns them.</summary>
    /// <param name="state">Pending or closed.</param>
    /// <param name="limit">Most ids to return for the closed list.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Task ids the caller may resolve (pending) or may see (closed).</returns>
    /// <exception cref="Domain.Exceptions.ApprovalsServiceUnavailableException">The Approvals API could not be reached or failed.</exception>
    Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default);

    /// <summary>Lists ONE page of the ids of tasks the caller may see, cut inside the Approvals data query (project scope and
    /// assignee rules are applied before the count and the page).</summary>
    /// <param name="state">Pending or closed.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="filter">Optional project, SLA and decided-since narrowing (the same filter the summary counts use).</param>
    /// <returns>The page's ids and the total the caller may see.</returns>
    /// <exception cref="Domain.Exceptions.ApprovalsServiceUnavailableException">The Approvals API could not be reached or failed.</exception>
    Task<ApprovalTaskIdPage> ListVisibleTaskIdsPageAsync(ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, ApprovalListFilterSpec? filter = null);
}
