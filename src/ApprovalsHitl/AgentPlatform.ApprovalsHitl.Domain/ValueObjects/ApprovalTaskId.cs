// File: ApprovalTaskId.cs
// Strongly-typed identifier for a hitl.ApprovalTasks row. Kept as a local value type (no shared
// kernel exists across components yet, per the same precedent build-observability-library's and
// build-workflow-registry's own ledger entries already recorded for their own cross-cutting
// identifiers) so IApprovalTaskService's signature can't be called with a bare Guid meant for a
// different identifier (RunId, UserId) by accident.

namespace AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>hitl.ApprovalTasks</c> row. Equality is by value, never by reference.
/// </summary>
public readonly record struct ApprovalTaskId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates an <see cref="ApprovalTaskId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public ApprovalTaskId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("An approval task identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Generates a brand-new, random <see cref="ApprovalTaskId"/> for a newly created task.</summary>
    public static ApprovalTaskId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
