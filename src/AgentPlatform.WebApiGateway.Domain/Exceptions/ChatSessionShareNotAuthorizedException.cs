// File: ChatSessionShareNotAuthorizedException.cs
// Thrown by IChatSessionStore.ShareSessionAsync/RevokeShareAsync when the caller is not the
// session's real owner - "only the owner may share" is a genuine authorization rule, not a
// formality (see that interface's own doc comments), so a non-owner's attempt is a real failure,
// never a silent no-op. Mapped to HTTP 403 at the Api layer
// (WorkflowStudioChatSessionsController.Share/RevokeShare) - the caller already knows the session
// exists (they are not guessing an id), so 403 (not 404) is the honest response here, unlike
// GetSessionAsync's deliberate "null means 404" existence-hiding for an unrelated, unauthorized
// caller.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when a caller who is not a chat session's owner attempts an owner-only operation (sharing or revoking a share) on it.</summary>
public sealed class ChatSessionShareNotAuthorizedException : Exception
{
    /// <summary>The session the caller attempted to act on, for logging.</summary>
    public Guid SessionId { get; }

    /// <summary>The caller who is not this session's owner, for logging.</summary>
    public Guid CallerUserId { get; }

    /// <summary>
    /// Creates the exception for the given session and non-owner caller.
    /// </summary>
    /// <param name="sessionId">The session the caller attempted to act on.</param>
    /// <param name="callerUserId">The caller who is not this session's owner.</param>
    public ChatSessionShareNotAuthorizedException(Guid sessionId, Guid callerUserId)
        : base($"User '{callerUserId}' is not the owner of chat session '{sessionId}' and may not share or revoke access to it.")
    {
        SessionId = sessionId;
        CallerUserId = callerUserId;
    }
}
