// File: RunId.cs
// A thin, strongly-typed wrapper over the Guid identifying an execution.RunHistory row - the run
// whose orchestration a given approval task pauses. Kept local to this component (no shared
// kernel exists yet, matching build-credential-broker's own identically-reasoned RunId.cs).

namespace AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>execution.RunHistory</c> row - the run an approval task belongs to.
/// Equality is by value, never by reference.
/// </summary>
public readonly record struct RunId
{
    /// <summary>The underlying run identifier.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="RunId"/> wrapping the given <see cref="Guid"/>.
    /// </summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/> - an empty run id can never
    /// correspond to a real row.</param>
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

    /// <summary>Renders the underlying Guid, for logging and event correlation.</summary>
    public override string ToString() => Value.ToString();
}
