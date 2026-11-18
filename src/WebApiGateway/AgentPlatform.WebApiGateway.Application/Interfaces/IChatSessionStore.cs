// File: IChatSessionStore.cs
// Backs the user's own explicit request (relayed on top of the already-Approved, already-shipped
// Workflow Studio AI chat - WorkflowStudioChatController.cs): "store all conversations/sessions,
// per user, per project, to resume and make edits later, can be shared to different team members."
// This interface owns the authorization semantics for every operation it exposes; the HTTP layer
// (WorkflowStudioChatSessionsController) only translates its real exceptions to status codes, it
// does not re-decide who may do what. Parameters are plain Guid, not this component's own
// WebApiGateway.Domain.ValueObjects.TenantId/UserId, so the signatures below match this chunk's
// own dispatch brief exactly - the Api layer resolves those value objects (from the ambient tenant
// accessor and the validated "sub" claim, per ApprovalsController.ResolveUserId's own pattern) and
// unwraps them to .Value at the call site.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One message within a <see cref="ChatSessionDetail"/>, in sequence order.</summary>
/// <param name="Role">"user" or "assistant".</param>
/// <param name="Content">The message text.</param>
/// <param name="CreatedAt">When this message was appended.</param>
public sealed record ChatMessageDto(string Role, string Content, DateTime CreatedAt);

/// <summary>The full detail of one chat session, including every message, as returned to a caller who is authorized to see it (its owner, or a user it was shared with).</summary>
/// <param name="SessionId">The session's identity.</param>
/// <param name="Title">The session's human-readable label.</param>
/// <param name="ProjectId">The project this session is scoped to, if any.</param>
/// <param name="WorkflowId">The workflow this session is scoped to, if any.</param>
/// <param name="OwnerUserId">The user who created this session.</param>
/// <param name="IsOwner">Whether the caller who requested this detail is <paramref name="OwnerUserId"/> (as opposed to a user it was only shared with) - Console uses this to decide whether to show sharing controls.</param>
/// <param name="Messages">Every message in this session, oldest first.</param>
/// <param name="SharedWithUserIds">Users this session is currently shared with. Populated only for the owner (empty for a shared-with viewer) so the share dialog can list and revoke without leaking the sharing graph to non-owners.</param>
public sealed record ChatSessionDetail(
    Guid SessionId,
    string Title,
    Guid? ProjectId,
    Guid? WorkflowId,
    Guid OwnerUserId,
    bool IsOwner,
    IReadOnlyList<ChatMessageDto> Messages,
    IReadOnlyList<Guid>? SharedWithUserIds = null);

/// <summary>One row of a session list - deliberately message-free (Console's session list never needs to render every message just to show a title/timestamp), unlike <see cref="ChatSessionDetail"/>.</summary>
/// <param name="SessionId">The session's identity.</param>
/// <param name="Title">The session's human-readable label.</param>
/// <param name="ProjectId">The project this session is scoped to, if any.</param>
/// <param name="WorkflowId">The workflow this session is scoped to, if any.</param>
/// <param name="UpdatedAt">When this session last received a new message - the sort key <see cref="IChatSessionStore.ListSessionsAsync"/> orders by, newest first.</param>
/// <param name="IsOwner">Whether the caller who requested this list is this session's owner (as opposed to a user it was only shared with).</param>
/// <param name="OwnerUserId">The session's owner - lets the session switcher label a shared-with-me session with who owns it.</param>
public sealed record ChatSessionSummary(Guid SessionId, string Title, Guid? ProjectId, Guid? WorkflowId, DateTime UpdatedAt, bool IsOwner, Guid OwnerUserId = default);

/// <summary>
/// Persists and retrieves Workflow Studio chat sessions, per tenant, per owning user, with
/// explicit per-session sharing to other team members. Every method below states precisely who
/// may call it and why - this interface, not the Api controller, is where that authorization is
/// decided.
/// </summary>
public interface IChatSessionStore
{
    /// <summary>
    /// Creates a new session, owned by <paramref name="ownerUserId"/>. Any authenticated caller
    /// may create a session for themselves (ownership is never granted to anyone else at creation
    /// time) - there is no further authorization check here beyond the caller being the tenant
    /// member they claim to be, which the Api layer has already established via the validated
    /// "sub" claim before this is ever called.
    /// </summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="ownerUserId">The creating (and owning) user.</param>
    /// <param name="projectId">The project to scope this session to, if any.</param>
    /// <param name="workflowId">The workflow to scope this session to, if any.</param>
    /// <param name="title">A human-readable label for the session.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The new session's id.</returns>
    Task<Guid> CreateSessionAsync(Guid tenantId, Guid ownerUserId, Guid? projectId, Guid? workflowId, string title, CancellationToken ct);

    /// <summary>
    /// Appends one message to an existing session and bumps its <c>UpdatedAt</c> timestamp. This
    /// method does not itself re-check who may append (the controller only ever calls it for the
    /// session the current chat request is already scoped to, immediately after a real LLM turn
    /// completed for that same caller) - it DOES, however, enforce that the session actually
    /// exists for this tenant, since appending to a session id that silently doesn't exist (a typo,
    /// a stale id, cross-tenant data) must never be mistaken for a successful save.
    /// </summary>
    /// <param name="sessionId">The session to append to.</param>
    /// <param name="tenantId">The tenant the session must belong to.</param>
    /// <param name="role">"user" or "assistant".</param>
    /// <param name="content">The message text.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.ChatSessionNotFoundException">Thrown when no session with <paramref name="sessionId"/> exists for <paramref name="tenantId"/> - never a silent no-op.</exception>
    Task AppendMessageAsync(Guid sessionId, Guid tenantId, string role, string content, CancellationToken ct);

    /// <summary>
    /// Loads one session's full detail, including every message, but ONLY for a caller who is
    /// either the session's owner or a user it was explicitly shared with. Any other caller - and
    /// a session that does not exist at all for this tenant - both produce the identical
    /// <see langword="null"/> result, deliberately: this is a 404 at the Api layer, never a 403,
    /// so an unauthorized caller cannot distinguish "this session doesn't exist" from "this
    /// session exists but isn't yours" (the same existence-hiding discipline
    /// RunNotFoundException.cs already documents for execution.RunHistory).
    /// </summary>
    /// <param name="sessionId">The session to load.</param>
    /// <param name="tenantId">The tenant the session must belong to.</param>
    /// <param name="callerUserId">The caller requesting this detail.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The session detail, or <see langword="null"/> if it does not exist for this tenant or the caller may not see it.</returns>
    Task<ChatSessionDetail?> GetSessionAsync(Guid sessionId, Guid tenantId, Guid callerUserId, CancellationToken ct);

    /// <summary>
    /// Lists every session <paramref name="callerUserId"/> may see: sessions they own, plus
    /// sessions explicitly shared with them - never another tenant member's unrelated session.
    /// Ordered newest-<c>UpdatedAt</c>-first, matching Console's own "most recently active
    /// conversation first" session list.
    /// </summary>
    /// <param name="tenantId">The tenant to list within.</param>
    /// <param name="callerUserId">The caller the list is scoped to.</param>
    /// <param name="projectId">If supplied, restricts the list to sessions scoped to this project only.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <param name="workflowId">If supplied, restricts the list to sessions scoped to this workflow only - the Studio chat panel scopes its session switcher to the open workflow.</param>
    Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(Guid tenantId, Guid callerUserId, Guid? projectId, CancellationToken ct, Guid? workflowId = null, IReadOnlyCollection<Guid>? accessibleProjectIds = null);

    /// <summary>
    /// Whether <paramref name="callerUserId"/> may write into the session: true only for its owner
    /// or a user it was shared with. A missing session, a cross-tenant session and a not-yours
    /// session all return false identically (the Api answers 404 for all three), so the chat
    /// endpoint cannot be used to probe for session ids or to inject messages into someone else's
    /// conversation.
    /// </summary>
    /// <param name="sessionId">The session to check.</param>
    /// <param name="tenantId">The tenant the session must belong to.</param>
    /// <param name="callerUserId">The caller who wants to append.</param>
    /// <param name="ct">Propagates cancellation.</param>
    Task<bool> CanAccessSessionAsync(Guid sessionId, Guid tenantId, Guid callerUserId, CancellationToken ct);

    /// <summary>
    /// Grants another tenant member read access to this session. Owner-only: a real authorization
    /// rule, not a formality, since sharing is how "this session can be seen by someone other than
    /// its creator" becomes true at all - letting anyone but the owner grant that would let any
    /// team member silently expose any other member's conversation.
    /// </summary>
    /// <param name="sessionId">The session to share.</param>
    /// <param name="tenantId">The tenant the session must belong to.</param>
    /// <param name="ownerUserId">The caller, who must be this session's actual owner.</param>
    /// <param name="shareWithUserId">The user to grant access to.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.ChatSessionNotFoundException">Thrown when no session with <paramref name="sessionId"/> exists for <paramref name="tenantId"/>.</exception>
    /// <exception cref="Domain.Exceptions.ChatSessionShareNotAuthorizedException">Thrown when <paramref name="ownerUserId"/> is not this session's actual owner.</exception>
    Task ShareSessionAsync(Guid sessionId, Guid tenantId, Guid ownerUserId, Guid shareWithUserId, CancellationToken ct);

    /// <summary>
    /// Revokes a previously granted share. Owner-only, for the identical reason <see cref="ShareSessionAsync"/> is - only the owner may decide who loses access, same as who may grant it.
    /// </summary>
    /// <param name="sessionId">The session to revoke access to.</param>
    /// <param name="tenantId">The tenant the session must belong to.</param>
    /// <param name="ownerUserId">The caller, who must be this session's actual owner.</param>
    /// <param name="sharedWithUserId">The user whose access is being revoked.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.ChatSessionNotFoundException">Thrown when no session with <paramref name="sessionId"/> exists for <paramref name="tenantId"/>.</exception>
    /// <exception cref="Domain.Exceptions.ChatSessionShareNotAuthorizedException">Thrown when <paramref name="ownerUserId"/> is not this session's actual owner.</exception>
    Task RevokeShareAsync(Guid sessionId, Guid tenantId, Guid ownerUserId, Guid sharedWithUserId, CancellationToken ct);
}
