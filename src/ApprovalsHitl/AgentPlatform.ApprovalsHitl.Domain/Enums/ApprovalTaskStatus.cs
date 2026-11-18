// File: ApprovalTaskStatus.cs
// Mirrors ref.ApprovalStatusCodes (data-model-specification.md §4.0/§4.4) exactly - two values,
// 'Pending' and 'Resolved'. Kept as a real C# enum (not a magic string sprinkled through the
// codebase) with explicit ToCode/ParseCode conversions at the one persistence boundary that needs
// the raw column value, matching build-workflow-registry's WorkflowVersionStatus precedent.

namespace AgentPlatform.ApprovalsHitl.Domain.Enums;

/// <summary>The lifecycle state of a <c>hitl.ApprovalTasks</c> row.</summary>
public enum ApprovalTaskStatus
{
    /// <summary>Awaiting a human decision. The only state <c>ResolveAsync</c>'s conditional
    /// update ever transitions away from.</summary>
    Pending = 0,

    /// <summary>A decision has been recorded. Terminal - a resolved task is never reopened.</summary>
    Resolved = 1,

    /// <summary>Closed because its run was cancelled; neither approved nor rejected (ref.ApprovalStatusCodes 'Cancelled').</summary>
    Cancelled = 2,
}

/// <summary>Conversions between <see cref="ApprovalTaskStatus"/> and <c>ref.ApprovalStatusCodes.StatusCode</c>.</summary>
public static class ApprovalTaskStatusExtensions
{
    /// <summary>Renders the enum value as the exact string stored in <c>ref.ApprovalStatusCodes</c>.</summary>
    /// <param name="status">The status to render.</param>
    /// <returns>Either <c>"Pending"</c> or <c>"Resolved"</c>.</returns>
    public static string ToCode(this ApprovalTaskStatus status) => status switch
    {
        ApprovalTaskStatus.Pending => "Pending",
        ApprovalTaskStatus.Resolved => "Resolved",
        ApprovalTaskStatus.Cancelled => "Cancelled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown ApprovalTaskStatus."),
    };

    /// <summary>Parses a raw <c>ref.ApprovalStatusCodes.StatusCode</c> value back into the enum.</summary>
    /// <param name="code">The raw column value.</param>
    /// <returns>The matching <see cref="ApprovalTaskStatus"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="code"/> matches
    /// neither known status code - a real schema/code drift, not a recoverable input error.</exception>
    public static ApprovalTaskStatus ParseCode(string code) => code switch
    {
        "Pending" => ApprovalTaskStatus.Pending,
        "Resolved" => ApprovalTaskStatus.Resolved,
        "Cancelled" => ApprovalTaskStatus.Cancelled,
        _ => throw new ArgumentOutOfRangeException(nameof(code), code, "Unknown ApprovalStatusCodes value."),
    };
}
