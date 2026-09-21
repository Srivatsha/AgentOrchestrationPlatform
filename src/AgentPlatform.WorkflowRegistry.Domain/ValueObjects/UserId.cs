// File: UserId.cs
// Strongly-typed identifier for a tenancy.Users row, as seen by this component (author or
// approver of a workflow version). Kept local to this component rather than referencing a shared
// kernel - none exists yet, per the same precedent build-observability-library's ledger entry
// already recorded for its own cross-cutting identifiers.

namespace AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a user (<c>tenancy.Users.UserId</c>), used here to
/// record who authored or approved a workflow version/promotion.
/// </summary>
public readonly record struct UserId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="UserId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The user's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public UserId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A user identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
