// File: WorkflowStudioChatSessionContracts.cs
// Wire shapes for WorkflowStudioChatSessionsController (api/v1/workflow-studio/sessions) - the
// persistence layer behind Workflow Studio's AI chat panel, backing the user's own request:
// "store all conversations/sessions, per user, per project, to resume and make edits later, can
// be shared to different team members." Kept thin, the same way WorkflowStudioChatContracts.cs
// is: IChatSessionStore's own DTOs (ChatSessionDetail/ChatSessionSummary/ChatMessageDto) already
// ARE the Application-layer contract, so these records exist only to shape the HTTP request
// bodies that have no Application-layer equivalent (CreateSessionAsync's loose parameters, and
// ShareAsync's single body field).

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>The request body for creating a new chat session.</summary>
/// <param name="ProjectId">The project to scope a workflow-less session to, if any. IGNORED when <paramref name="WorkflowId"/> is
/// supplied: the session's project is then the workflow's own project, resolved server-side.</param>
/// <param name="WorkflowId">The workflow to scope the session to, if any; it decides the session's project.</param>
/// <param name="Title">A human-readable label for the session.</param>
public sealed record CreateChatSessionHttpRequest(Guid? ProjectId, Guid? WorkflowId, string Title);

/// <summary>The response body for a successful session creation.</summary>
/// <param name="SessionId">The new session's id.</param>
public sealed record CreateChatSessionHttpResponse(Guid SessionId);

/// <summary>The request body for sharing a session with another team member.</summary>
/// <param name="UserId">The user to grant access to.</param>
public sealed record ShareChatSessionHttpRequest(Guid UserId);
