// File: WorkflowStudioChatContracts.cs
// Wire shapes for POST /api/v1/workflow-studio/chat (WorkflowStudioChatController) - the AI
// assistant panel in Agent Studio's right pane. Kept deliberately thin: this endpoint has no
// business logic of its own beyond shaping an LlmRequest and relaying the real ILlmGateway's
// result, so there is no separate Application-layer DTO pair the way Dashboard/Runs/Approvals
// have one - ILlmGateway/LlmRequest/LlmResponse already ARE the Application-layer contract here.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One turn of the chat conversation, as sent by Console's Workflow Studio chat panel.</summary>
/// <param name="Role">"user" or "assistant" - the two roles the chat panel ever sends back; the controller prepends its own "system" message.</param>
/// <param name="Content">The message text.</param>
public sealed record WorkflowStudioChatMessageHttpRequest(string Role, string Content);

/// <summary>The request body for a workflow-authoring chat turn.</summary>
/// <param name="WorkflowGraphJson">The current graph document, serialized exactly as Studio's own graphDocumentMapper produces it - given to the model as authoring context, never persisted by this endpoint.</param>
/// <param name="Messages">The conversation so far, oldest first, ending with the new user message.</param>
/// <param name="AvailableNodeTypesDescription">
/// Added 2026-11-01, per the user's own request that the assistant be able to build/edit the
/// workflow directly: a compact, client-generated-from-the-live-registry description of every
/// node type the assistant may propose adding (see Console's aiWorkflowEditParser.ts
/// describeNodeTypesForPrompt), embedded into the system prompt so the model proposes real, valid
/// typeIds/properties instead of inventing them. Optional/empty is tolerated (an older client, or
/// a session with no connector catalog loaded yet) - the model simply gets no type catalog that turn.
/// </param>
/// <param name="SessionId">
/// Added 2026-11-01, backing the user's own request to persist chat sessions ("store all
/// conversations/sessions, per user, per project, to resume and make edits later, can be shared
/// to different team members"). Optional, strictly backward-compatible: when
/// <see langword="null"/> (an older client, or a chat turn the author never saved as a session),
/// WorkflowStudioChatController.Chat's behavior is byte-for-byte unchanged from before this
/// session-persistence feature existed - no write happens. When supplied, it must already be a
/// session the caller owns or was shared (created via POST /api/v1/workflow-studio/sessions) -
/// this endpoint never creates a session implicitly.
/// </param>
/// <param name="WorkflowId">
/// The workflow being edited (optional). Used ONLY to derive which project the call is attributed to: the server
/// reads the project from the tenant's workflow definition, so a project id is never accepted from the client.
/// A missing or other-tenant workflow is 404. Without it, the chat session's project (if a SessionId is given) is used.
/// </param>
/// <param name="ProjectContext">
/// Optional (17e, 2026-11-29): the NAMES of the open project's work queues, agents, tools, approved connections and assets, built by the Console
/// from lists it already loads. Treated as untrusted data: capped, its delimiter marker neutralized, and appended to the system prompt in a block
/// that tells the model it is data only. It carries no authority, grants no access and is never stored. Absent or blank: the prompt is unchanged.
/// </param>
// Updated 2026-11-29 (17e): optional ProjectContext, documented on the controller's block builder (DATA ONLY: names of things in the project).
public sealed record WorkflowStudioChatHttpRequest(
    string WorkflowGraphJson,
    IReadOnlyList<WorkflowStudioChatMessageHttpRequest> Messages,
    string? AvailableNodeTypesDescription = null,
    Guid? SessionId = null,
    Guid? WorkflowId = null,
    string? ProjectContext = null);

/// <summary>
/// The response body. Always HTTP 200 when the Gateway pipeline itself ran (ILlmGateway.CompleteAsync
/// never throws for a provider-side failure - see its own doc comment) - <see cref="IsError"/>
/// distinguishes "the model declined/failed" from a real completion, exactly as LlmResponse does.
/// </summary>
/// <param name="CompletionText">The model's reply, or <see langword="null"/> when <see cref="IsError"/> is true.</param>
/// <param name="IsError">Whether the underlying provider call failed (e.g. no API key configured in this environment).</param>
/// <param name="ErrorMessage">The failure detail, when <see cref="IsError"/> is true.</param>
public sealed record WorkflowStudioChatHttpResponse(string? CompletionText, bool IsError, string? ErrorMessage);
