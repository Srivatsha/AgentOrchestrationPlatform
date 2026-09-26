// File: CreateApprovalTaskContract.cs
// Wire-level request/response shapes for the approval-task endpoints - mapped to/from
// Application/Models/ at the boundary, per the Project structure convention ("a Domain entity is
// never serialized directly over the wire").

namespace AgentPlatform.ApprovalsHitl.Api.Contracts;

/// <summary>Wire-level request body for <c>POST /api/v1/approval-tasks</c>.</summary>
/// <param name="RunId">The run raising this approval gate.</param>
/// <param name="NodeId">The graph node that raised it.</param>
/// <param name="AssigneeRule">Who may resolve this task, as raw text (<c>"user:&lt;guid&gt;"</c> or <c>"role:&lt;name&gt;"</c>).</param>
/// <param name="SlaWindowMinutes">How many minutes from creation the resolver has before SLA breach.</param>
public sealed record CreateApprovalTaskContract(Guid RunId, string NodeId, string AssigneeRule, int SlaWindowMinutes);

/// <summary>Wire-level request body for <c>POST /api/v1/approval-tasks/{id}/resolve</c>.</summary>
/// <param name="Decision">"Approved" or "Rejected".</param>
/// <param name="ResolverUserId">The caller resolving the task.</param>
/// <param name="Comment">An optional free-text comment.</param>
public sealed record ResolveApprovalTaskContract(string Decision, Guid ResolverUserId, string? Comment);

/// <summary>Wire-level response for a newly created approval task.</summary>
/// <param name="ApprovalTaskId">The new task's identity.</param>
public sealed record ApprovalTaskCreatedContract(Guid ApprovalTaskId);
