// File: ApprovalTaskPage.cs
// One page of approval-task rows plus the total across all pages, returned by the IApprovalTaskQuery page methods
// (build-console-pagination). The page is cut inside the database query, AFTER the project-scope and assignee filters,
// so TotalCount never counts a task the caller cannot see. Plain DTO, no behavior.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>One page of task rows and the total number of tasks the caller may see in that list.</summary>
/// <typeparam name="T">The row type (<see cref="ApprovalTaskSummary"/> or <see cref="ApprovalTaskDetail"/>).</typeparam>
/// <param name="Items">The rows of the requested page.</param>
/// <param name="TotalCount">How many tasks the caller may see in this list across all pages.</param>
public sealed record ApprovalTaskPage<T>(IReadOnlyList<T> Items, int TotalCount);
