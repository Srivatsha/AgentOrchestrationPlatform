// File: SessionId.cs
// A thin, strongly-typed wrapper over the Guid identifying one bootstrapped session instance.
// Distinct from RunId because a single run could, in principle, open more than one session
// across its lifetime (e.g. a retried node) - SessionId identifies exactly one open/close
// lifecycle, RunId identifies the workflow run that lifecycle serves.

namespace AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// Identifies one session bootstrapped by an <c>ISessionProvider</c>. Equality is by value.
/// </summary>
public readonly record struct SessionId
{
    /// <summary>The underlying session identifier.</summary>
    public Guid Value { get; }

    /// <summary>Creates a <see cref="SessionId"/> wrapping the given <see cref="Guid"/>.</summary>
    /// <param name="value">Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is <see cref="Guid.Empty"/>.</exception>
    public SessionId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("SessionId cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>Creates a new, random <see cref="SessionId"/> - used at session-open time.</summary>
    /// <returns>A freshly minted, non-empty <see cref="SessionId"/>.</returns>
    public static SessionId NewSessionId() => new(Guid.NewGuid());

    /// <summary>Renders the underlying Guid, for logging and recording-index rows.</summary>
    public override string ToString() => Value.ToString();
}
