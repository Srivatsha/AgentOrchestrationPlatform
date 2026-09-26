// File: ApprovalTaskSummary.cs
// The lighter-weight row shape a task-inbox listing needs (IApprovalTaskQuery.
// GetPendingForAssigneeAsync) - deliberately not the full ApprovalTaskDetail, since a list view
// never needs the resolution fields a Pending task doesn't have populated yet.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>One row of a Pending-task inbox listing.</summary>
public sealed record ApprovalTaskSummary(ApprovalTaskId ApprovalTaskId, RunId RunId, string NodeId, DateTimeOffset SlaDeadline, DateTimeOffset CreatedAt);
