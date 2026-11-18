// File: SessionExpiredException.cs
// Thrown whenever code tries to use a session (issue a command) after its backing credential
// lease's TTL has been reached, or after it has been explicitly closed. This is the enforcement
// mechanism (not just documentation) behind "a session can never outlive its credential lease" -
// see AgentSession.EnsureUsable, which is what raises this.

namespace AgentPlatform.AgentRuntime.Domain.Exceptions;

/// <summary>
/// Thrown when a caller attempts to use a session that is no longer usable - either its
/// credential lease's TTL has passed, or it has already been closed.
/// </summary>
public sealed class SessionExpiredException : Exception
{
    /// <summary>The session that is no longer usable.</summary>
    public Guid SessionId { get; }

    /// <summary>
    /// Creates a <see cref="SessionExpiredException"/> for the given session.
    /// </summary>
    /// <param name="sessionId">The session that is no longer usable.</param>
    /// <param name="reason">Human-readable explanation (e.g. "credential lease expired at ...", "session already closed").</param>
    public SessionExpiredException(Guid sessionId, string reason)
        : base($"Session {sessionId} is no longer usable: {reason}")
    {
        SessionId = sessionId;
    }
}
