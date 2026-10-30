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
public sealed record WorkflowStudioChatHttpRequest(string WorkflowGraphJson, IReadOnlyList<WorkflowStudioChatMessageHttpRequest> Messages);

/// <summary>
/// The response body. Always HTTP 200 when the Gateway pipeline itself ran (ILlmGateway.CompleteAsync
/// never throws for a provider-side failure - see its own doc comment) - <see cref="IsError"/>
/// distinguishes "the model declined/failed" from a real completion, exactly as LlmResponse does.
/// </summary>
/// <param name="CompletionText">The model's reply, or <see langword="null"/> when <see cref="IsError"/> is true.</param>
/// <param name="IsError">Whether the underlying provider call failed (e.g. no API key configured in this environment).</param>
/// <param name="ErrorMessage">The failure detail, when <see cref="IsError"/> is true.</param>
public sealed record WorkflowStudioChatHttpResponse(string? CompletionText, bool IsError, string? ErrorMessage);
