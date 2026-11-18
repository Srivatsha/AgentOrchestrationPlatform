// File: TriggerId.cs
// Strongly-typed identifier for a registry.Triggers row. See WorkflowId.cs for the rationale.

namespace AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a registered trigger (<c>registry.Triggers.TriggerId</c>).
/// </summary>
public readonly record struct TriggerId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="TriggerId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The trigger's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public TriggerId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A trigger identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Generates a brand-new, random <see cref="TriggerId"/> for a newly registered trigger.</summary>
    /// <returns>A freshly generated, valid <see cref="TriggerId"/>.</returns>
    public static TriggerId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
