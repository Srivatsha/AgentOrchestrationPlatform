// File: WorkflowVersionId.cs
// A thin, strongly-typed wrapper over the Guid identifying a registry.WorkflowVersions row -
// used to look up which credential scopes that version declared at authoring time. See
// RunId.cs's header for why this is a local value type rather than a shared-kernel one.

namespace AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>registry.WorkflowVersions</c> row. Equality is by value.
/// </summary>
public readonly record struct WorkflowVersionId
{
    /// <summary>The underlying workflow version identifier.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="WorkflowVersionId"/> wrapping the given <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public WorkflowVersionId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("WorkflowVersionId cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Renders the underlying Guid, for logging and audit rows.</summary>
    public override string ToString() => Value.ToString();
}
