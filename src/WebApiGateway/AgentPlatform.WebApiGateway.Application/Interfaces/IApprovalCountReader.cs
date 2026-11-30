// File: IApprovalCountReader.cs
// The Gateway's port for the approval tab badges and summary cards: how many Pending approval tasks are waiting in the caller's inbox and in the
// team view, how many of the inbox are overdue or due within 24 hours, and how many decisions the caller's visible tasks received since an instant
// (with their average time). Implemented in process over the Approvals query, which counts with the very queries (and the very filter) behind the
// lists (project scope, assignee rule and tenant included), so a count always equals its list's total. Never loads rows.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>The two approval-task counts the caller sees on the inbox tabs.</summary>
/// <param name="Inbox">Pending tasks the caller may decide (the Inbox list total).</param>
/// <param name="Team">Pending tasks in the Team list total (the caller's own plus every task of a reachable project).</param>
public sealed record ApprovalTaskCounts(int Inbox, int Team);

/// <summary>The approval summary: tab counts, SLA cards and the completed-this-week card.</summary>
/// <param name="Inbox">Pending tasks the caller may decide.</param>
/// <param name="Team">Pending tasks in the Team list.</param>
/// <param name="Overdue">Inbox tasks whose SLA has passed.</param>
/// <param name="DueSoon">Inbox tasks within SLA and due in the next 24 hours.</param>
/// <param name="CompletedCount">Tasks decided at or after the window start that the caller may see.</param>
/// <param name="AverageDecisionSeconds">Mean seconds from request to decision for those, or null when none.</param>
public sealed record ApprovalTaskSummaryCounts(int Inbox, int Team, int Overdue, int DueSoon, int CompletedCount, double? AverageDecisionSeconds);

/// <summary>Counts the caller's pending approval tasks without loading them.</summary>
public interface IApprovalCountReader
{
    /// <summary>Counts the Inbox and Team lists for the validated caller (all projects).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The two counts.</returns>
    /// <exception cref="Domain.Exceptions.ApprovalNotPermittedException">The request has no user principal.</exception>
    Task<ApprovalTaskCounts> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>Counts everything the summary shows for the validated caller, optionally for one project.</summary>
    /// <param name="projectId">Narrow every count to this project (the caller must already have been checked to reach it), or null for all projects.</param>
    /// <param name="decidedSince">Start of the completed window (UTC instant).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The summary counts.</returns>
    /// <exception cref="Domain.Exceptions.ApprovalNotPermittedException">The request has no user principal.</exception>
    Task<ApprovalTaskSummaryCounts> SummaryAsync(Guid? projectId, DateTime decidedSince, CancellationToken cancellationToken = default);
}
