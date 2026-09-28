// File: WorkflowVersionId.cs
// This chunk's own local WorkflowVersionId, mirroring AgentPlatform.WorkflowRegistry.Domain.
// ValueObjects.WorkflowVersionId's shape (see WorkflowId.cs in this folder for why a local
// mirror exists rather than a shared type). Populated on execution.RunHistory.WorkflowVersionId
// once IPromotedWorkflowVersionResolver has resolved which promoted version a run executes.

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a promoted workflow version
/// (<c>registry.WorkflowVersions.WorkflowVersionId</c>, <c>execution.RunHistory.WorkflowVersionId</c>).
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

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
