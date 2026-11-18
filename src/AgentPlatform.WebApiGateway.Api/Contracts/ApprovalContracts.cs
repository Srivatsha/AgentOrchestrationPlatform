// File: ApprovalContracts.cs
// Wire-level shapes for ApprovalsController (component-technical-specification.md sections 1 and 22).
// Resolve keeps the literal shape section 1 fixes (IApprovalClient.resolve(taskId, decision:
// "approved" | "rejected", comment?)). The list and detail shapes replace the earlier row that echoed a
// caller-supplied assignee: every field here is read from the task, its run and the registry.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/approvals/{taskId}/resolve</c>. There is no resolver field: the resolver is the caller's token.</summary>
/// <param name="Decision">Exactly "approved" or "rejected".</param>
/// <param name="Comment">Required when rejecting.</param>
public sealed record ResolveApprovalHttpRequest(string Decision, string? Comment);

/// <summary>One approval task in the inbox.</summary>
/// <param name="TaskId">The task.</param>
/// <param name="RunId">The run that raised it (link to <c>/runs/{runId}</c>).</param>
/// <param name="NodeId">The approval node's id.</param>
/// <param name="NodeName">The node's display name.</param>
/// <param name="AssigneeKind">"role" or "user".</param>
/// <param name="Assignee">The real assignee: the role name, or the user's display name.</param>
/// <param name="Status">Pending, Resolved or Cancelled.</param>
/// <param name="CreatedAt">When it was raised.</param>
/// <param name="SlaDueAt">When it breaches its SLA.</param>
/// <param name="SlaBreached">True when the deadline has passed and the task is still pending.</param>
/// <param name="WorkflowId">The run's workflow.</param>
/// <param name="WorkflowName">That workflow's name.</param>
/// <param name="WorkflowVersionNumber">The version number the run executes.</param>
/// <param name="ResolvedBy">Who resolved it.</param>
/// <param name="ResolvedByName">That person's display name.</param>
/// <param name="Decision">Approved or Rejected.</param>
/// <param name="Comment">The resolver's comment.</param>
/// <param name="ResolvedAt">When it was resolved, or closed by its run being cancelled.</param>
/// <param name="ProjectId">The workflow's project, or null when it has none (added by build-workflow-names-per-project).</param>
/// <param name="ProjectName">The project's name, resolved server-side and released only for a project the caller may reach; null otherwise (added by build-workflow-names-per-project).</param>
public sealed record ApprovalTaskHttpResponse(
    string TaskId,
    string RunId,
    string NodeId,
    string NodeName,
    string AssigneeKind,
    string Assignee,
    string Status,
    DateTime CreatedAt,
    DateTime SlaDueAt,
    bool SlaBreached,
    Guid? WorkflowId,
    string? WorkflowName,
    int? WorkflowVersionNumber,
    Guid? ResolvedBy,
    string? ResolvedByName,
    string? Decision,
    string? Comment,
    DateTime? ResolvedAt,
    Guid? ProjectId = null,
    string? ProjectName = null);

/// <summary>A task with the context a decision needs.</summary>
/// <param name="Task">The task.</param>
/// <param name="RunInputJson">The run's input payload, shortened for display.</param>
/// <param name="PrecedingOutputJson">What the node before the approval produced, shortened for display.</param>
/// <param name="Truncated">True when either value was shortened.</param>
public sealed record ApprovalTaskDetailHttpResponse(ApprovalTaskHttpResponse Task, string? RunInputJson, string? PrecedingOutputJson, bool Truncated);
