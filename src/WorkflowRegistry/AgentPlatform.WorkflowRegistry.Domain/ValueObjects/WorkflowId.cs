// File: WorkflowId.cs
// Strongly-typed identifier for a registry.WorkflowDefinitions row. Kept as its own type (rather
// than a bare Guid) so a WorkflowId can never be silently passed where a WorkflowVersionId or
// UserId was expected - the same rationale AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId
// documents for tenant identity. This type is intentionally NOT that library's TenantId: a
// workflow identity is this component's own concept, unrelated to tenant scoping.

namespace AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a workflow definition
/// (<c>registry.WorkflowDefinitions.WorkflowId</c>).
/// </summary>
public readonly record struct WorkflowId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="WorkflowId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The workflow's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public WorkflowId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A workflow identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Generates a brand-new, random <see cref="WorkflowId"/> for a newly created workflow.</summary>
    /// <returns>A freshly generated, valid <see cref="WorkflowId"/>.</returns>
    public static WorkflowId New() => new(Guid.NewGuid());

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
