// File: ChatSessionNotFoundException.cs
// Thrown by IChatSessionStore.AppendMessageAsync when no session with the given id exists for the
// calling tenant - per that method's own doc comment, this must never be a silent no-op (an
// append against a session id that does not exist, or exists under a different tenant, is a real
// caller error, not a benign race). Deliberately the SAME exception whether the session genuinely
// doesn't exist or exists under a different tenant - the same cross-tenant-existence-leak
// avoidance RunNotFoundException.cs already documents for execution.RunHistory.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when a chat session does not exist for the calling tenant.</summary>
public sealed class ChatSessionNotFoundException : Exception
{
    /// <summary>The session id that could not be found, for logging.</summary>
    public Guid SessionId { get; }

    /// <summary>
    /// Creates the exception for the given session id.
    /// </summary>
    /// <param name="sessionId">The session id that was requested but not found (or not visible to this tenant).</param>
    public ChatSessionNotFoundException(Guid sessionId)
        : base($"Chat session '{sessionId}' was not found.")
    {
        SessionId = sessionId;
    }
}
