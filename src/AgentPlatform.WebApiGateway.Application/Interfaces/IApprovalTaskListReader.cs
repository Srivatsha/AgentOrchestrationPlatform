// File: IApprovalTaskListReader.cs
// Added 2026-10-30: component-technical-specification.md §1 (IApprovalClient.listPendingTasks)
// has always required this, but no backing route existed (§3 never specified one; Console's own
// HttpApprovalClient.ts called the assumed URL knowing it would be MSW-mocked - see that file's
// own header). This is a read-only addition; it does not touch ResolveAsync/IApprovalTaskService,
// which remains the already-disclosed, deferred build-approvals-hitl wiring gap.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One pending (or resolved) approval task, as listed for the Console's inbox.</summary>
/// <param name="TaskId">The task's identity (<c>hitl.ApprovalTasks.ApprovalTaskId</c>).</param>
/// <param name="RunId">The paused run this task belongs to.</param>
/// <param name="AssigneeRule">The assignee rule this task was raised against (e.g. a role name) -
/// <c>hitl.ApprovalTasks.AssigneeRule</c> is a rule, not a literal user id; this chunk does not yet
/// resolve rule membership, so every pending task in the tenant is listed regardless of the
/// caller-supplied assignee filter (an honest simplification, not a silent one - see
/// EfApprovalTaskListReader.cs's own header).</param>
/// <param name="NodeId">The paused node's id, used to build a human-readable reason.</param>
/// <param name="Status">"Pending" or "Resolved".</param>
/// <param name="CreatedAt">When the task was raised.</param>
/// <param name="SlaDeadline">When this task breaches its SLA.</param>
public sealed record ApprovalTaskListItem(string TaskId, string RunId, string AssigneeRule, string NodeId, string Status, DateTime CreatedAt, DateTime SlaDeadline);

/// <summary>Read-only listing for the Console's approval inbox. Never resolves anything - see <see cref="IApprovalTaskService"/> for that.</summary>
public interface IApprovalTaskListReader
{
    /// <summary>Lists Pending approval tasks for the ambient tenant.</summary>
    /// <param name="tenantId">The tenant to list tasks for.</param>
    Task<IReadOnlyList<ApprovalTaskListItem>> ListPendingAsync(TenantId tenantId);
}
