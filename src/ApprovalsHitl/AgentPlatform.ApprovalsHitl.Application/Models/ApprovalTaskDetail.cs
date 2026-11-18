// File: ApprovalTaskDetail.cs
// Read-side projection returned by IApprovalTaskQuery.GetByIdAsync - a use-case-level model, not
// a Domain entity, since a dashboard's read shape (e.g. a rendered assignee-rule string) is
// allowed to diverge from the aggregate's own invariants-carrying shape over time without forcing
// a Domain change.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Full read-side detail of one approval task.</summary>
public sealed record ApprovalTaskDetail(
    ApprovalTaskId ApprovalTaskId,
    RunId RunId,
    string NodeId,
    string AssigneeRule,
    ApprovalTaskStatus Status,
    DateTimeOffset SlaDeadline,
    DateTimeOffset CreatedAt,
    UserId? ResolvedBy,
    ApprovalDecision? Decision,
    string? Comment,
    DateTimeOffset? ResolvedAt);
