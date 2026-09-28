// File: ApprovalDecision.cs
// Mirrors the decision vocabulary implied by component-technical-specification.md §1's
// IApprovalClient.resolve(taskId, decision: "approved" | "rejected", comment?) and §5's
// IApprovalTaskService.ResolveAsync(..., ApprovalDecision decision, ...) - see
// Application/Interfaces/IApprovalTaskService.cs's file header for the full mirroring rationale.

namespace AgentPlatform.WebApiGateway.Domain.Enums;

/// <summary>A human reviewer's decision on a pending approval task.</summary>
public enum ApprovalDecision
{
    /// <summary>The task was approved; the waiting orchestration should proceed.</summary>
    Approved,

    /// <summary>The task was rejected; the waiting orchestration should not proceed.</summary>
    Rejected
}
