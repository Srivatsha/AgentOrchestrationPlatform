// File: ApprovalDecision.cs
// Mirrors the CHECK (Decision IN ('Approved', 'Rejected')) constraint on hitl.ApprovalTasks.Decision
// (data-model-specification.md §4.4) - a real C# enum, never a bare string, so IApprovalTaskService.
// ResolveAsync's decision parameter (component-technical-specification.md §5) cannot be called
// with an arbitrary, unvalidated string.

namespace AgentPlatform.ApprovalsHitl.Domain.Enums;

/// <summary>A human's decision on a pending approval task.</summary>
public enum ApprovalDecision
{
    /// <summary>The gated action is allowed to proceed.</summary>
    Approved = 0,

    /// <summary>The gated action is refused; the waiting orchestration should treat this as a
    /// rejection, not an error.</summary>
    Rejected = 1,
}

/// <summary>Conversions between <see cref="ApprovalDecision"/> and <c>hitl.ApprovalTasks.Decision</c>'s raw column value.</summary>
public static class ApprovalDecisionExtensions
{
    /// <summary>Renders the enum value as the exact string the CHECK constraint accepts.</summary>
    /// <param name="decision">The decision to render.</param>
    /// <returns>Either <c>"Approved"</c> or <c>"Rejected"</c>.</returns>
    public static string ToCode(this ApprovalDecision decision) => decision switch
    {
        ApprovalDecision.Approved => "Approved",
        ApprovalDecision.Rejected => "Rejected",
        _ => throw new ArgumentOutOfRangeException(nameof(decision), decision, "Unknown ApprovalDecision."),
    };

    /// <summary>Parses a raw <c>hitl.ApprovalTasks.Decision</c> value back into the enum.</summary>
    /// <param name="code">The raw column value; must not be null (only set once resolved).</param>
    /// <returns>The matching <see cref="ApprovalDecision"/>.</returns>
    public static ApprovalDecision ParseCode(string code) => code switch
    {
        "Approved" => ApprovalDecision.Approved,
        "Rejected" => ApprovalDecision.Rejected,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown Decision value."),
    };
}
