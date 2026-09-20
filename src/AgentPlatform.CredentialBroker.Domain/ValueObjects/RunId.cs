// File: RunId.cs
// A thin, strongly-typed wrapper over the Guid identifying an execution.RunHistory row.
// Kept as a local value type (no shared kernel exists across components yet - see the
// project header) so IPolicyEvaluator/ICredentialBroker signatures can't be called with a
// bare Guid meant for a different identifier (TenantId, WorkflowVersionId) by accident.

namespace AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>execution.RunHistory</c> row - the run a credential request claims to
/// be acting on behalf of. Equality is by value, never by reference.
/// </summary>
public readonly record struct RunId
{
    /// <summary>The underlying run identifier.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="RunId"/> wrapping the given <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/> - an empty run id can never
    /// correspond to a real row and would defeat the "confirm the run is actually Running"
    /// policy check by construction.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public RunId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("RunId cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Renders the underlying Guid, for logging and audit rows.</summary>
    public override string ToString() => Value.ToString();
}
