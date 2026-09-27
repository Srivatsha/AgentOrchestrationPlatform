// File: RunId.cs
// A thin, strongly-typed wrapper over the Guid identifying an execution.RunHistory row - the
// run this session is opened on behalf of. Kept as a local value type (no shared kernel exists
// across components yet - the same gap build-credential-broker's and build-observability-library's
// own Domain projects already documented) so ISessionProvider signatures can't be called with a
// bare Guid meant for a different identifier (SessionId) by accident.

namespace AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// Identifies one <c>execution.RunHistory</c> row - the run a session is opened on behalf of.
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
    /// correspond to a real row, and Agent Runtime always opens a session on behalf of a
    /// specific, currently-executing run.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is <see cref="Guid.Empty"/>.</exception>
    public RunId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("RunId cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Renders the underlying Guid, for logging and recording-index rows.</summary>
    public override string ToString() => Value.ToString();
}
