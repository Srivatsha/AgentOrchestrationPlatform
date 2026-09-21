// File: WorkflowVersionId.cs
// Strongly-typed identifier for a registry.WorkflowVersions row. See WorkflowId.cs for the
// rationale behind wrapping identifiers in this component instead of passing bare Guids.

namespace AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for one versioned graph document
/// (<c>registry.WorkflowVersions.WorkflowVersionId</c>).
/// </summary>
public readonly record struct WorkflowVersionId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="WorkflowVersionId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The version's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public WorkflowVersionId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A workflow version identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Generates a brand-new, random <see cref="WorkflowVersionId"/> for a newly inserted version row.</summary>
    /// <returns>A freshly generated, valid <see cref="WorkflowVersionId"/>.</returns>
    public static WorkflowVersionId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
