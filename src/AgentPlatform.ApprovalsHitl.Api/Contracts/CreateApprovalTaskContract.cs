// File: CreateApprovalTaskContract.cs
// Wire-level request/response shapes for the approval-task endpoints - mapped to/from
// Application/Models/ at the boundary, per the Project structure convention ("a Domain entity is
// never serialized directly over the wire").

namespace AgentPlatform.ApprovalsHitl.Api.Contracts;

/// <summary>Wire-level request body for <c>POST /internal/v1/approval-tasks</c> (service token only).</summary>
/// <param name="RunId">The run raising this approval gate.</param>
/// <param name="NodeId">The graph node that raised it.</param>
/// <param name="AssigneeRule">Who may resolve this task, as raw text (<c>"user:&lt;guid&gt;"</c> or <c>"role:&lt;name&gt;"</c>).</param>
/// <param name="SlaWindowMinutes">How many minutes from creation the resolver has before SLA breach.</param>
public sealed record CreateApprovalTaskContract(Guid RunId, string NodeId, string AssigneeRule, int SlaWindowMinutes);

/// <summary>
/// Wire-level request body for <c>POST /api/v1/approval-tasks/{id}/resolve</c>. There is deliberately
/// NO resolver field: the resolver is the validated caller's "sub" claim. A <c>resolverUserId</c>
/// sent by a client is not part of this contract and is ignored.
/// </summary>
/// <param name="Decision">"Approved" or "Rejected".</param>
/// <param name="Comment">An optional free-text comment.</param>
public sealed record ResolveApprovalTaskContract(string Decision, string? Comment);

/// <summary>Wire-level response for a newly created approval task.</summary>
/// <param name="ApprovalTaskId">The new task's identity.</param>
public sealed record ApprovalTaskCreatedContract(Guid ApprovalTaskId);

/// <summary>Wire-level request body for <c>POST /internal/v1/approval-tasks/cancel-for-run</c> (service token only).</summary>
/// <param name="RunId">The cancelled run whose pending tasks are closed.</param>
public sealed record CancelApprovalTasksForRunContract(Guid RunId);

/// <summary>Wire-level response for the cancel-for-run call.</summary>
/// <param name="Closed">How many pending tasks were closed.</param>
public sealed record CancelApprovalTasksForRunResultContract(int Closed);

/// <summary>One row of the caller's pending list.</summary>
/// <param name="ApprovalTaskId">Task identity.</param>
/// <param name="RunId">The run it belongs to.</param>
/// <param name="NodeId">The approval node.</param>
/// <param name="SlaDeadline">When the task breaches its SLA.</param>
/// <param name="CreatedAt">When it was raised.</param>
public sealed record ApprovalTaskSummaryContract(Guid ApprovalTaskId, Guid RunId, string NodeId, DateTimeOffset SlaDeadline, DateTimeOffset CreatedAt);

/// <summary>Full detail of one task, including how it was closed.</summary>
/// <param name="ApprovalTaskId">Task identity.</param>
/// <param name="RunId">The run it belongs to.</param>
/// <param name="NodeId">The approval node.</param>
/// <param name="AssigneeRule">The raw rule text.</param>
/// <param name="Status">Pending, Resolved or Cancelled.</param>
/// <param name="SlaDeadline">When the task breaches its SLA.</param>
/// <param name="CreatedAt">When it was raised.</param>
/// <param name="ResolvedBy">Who resolved it, if resolved.</param>
/// <param name="Decision">Approved or Rejected, if resolved.</param>
/// <param name="Comment">The resolver's comment.</param>
/// <param name="ResolvedAt">When it was resolved, or closed by cancellation.</param>
public sealed record ApprovalTaskDetailContract(
    Guid ApprovalTaskId,
    Guid RunId,
    string NodeId,
    string AssigneeRule,
    string Status,
    DateTimeOffset SlaDeadline,
    DateTimeOffset CreatedAt,
    Guid? ResolvedBy,
    string? Decision,
    string? Comment,
    DateTimeOffset? ResolvedAt);
