// File: WorkflowStudioChatController.cs
// Backs Agent Studio's right-pane AI chat (merged into Console 2026-10-30, per the user's own
// "VS Code layout" spec: left nav, center canvas, right AI chat). Relays a chat turn through the
// real ILlmGateway pipeline (redaction -> routing -> rate limiting -> provider call -> budget
// accounting -> telemetry) - wired into this Gateway host for the first time by this change (see
// WebApiGatewayServiceCollectionExtensions.cs's own comment on AddObservability/AddLlmGateway).
//
// No real LLM provider API key exists anywhere in this environment (no Vault server is
// reachable; this platform never sources production keys from appsettings/env vars - see
// AddInMemoryProviderKeySecretStore's call site). Every real chat request therefore genuinely
// reaches the Anthropic provider adapter and genuinely fails at the key-fetch step. That is
// surfaced here as an honest WorkflowStudioChatHttpResponse { IsError: true, ErrorMessage: "No API
// key configured..." } - this endpoint never fabricates a completion to paper over that gap.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for Agent Studio's AI-assisted workflow chat.</summary>
[ApiController]
[Route("api/v1/workflow-studio")]
[Authorize]
public sealed class WorkflowStudioChatController : ControllerBase
{
    /// <summary>
    /// The system prompt every chat turn is grounded with. Deliberately scoped to "describe/
    /// suggest changes in words" rather than "I will edit the graph for you" - this chunk wires
    /// the real LLM call; it does not (yet) parse a structured edit-command response back into
    /// graph mutations, so the prompt must not promise a capability the response handling doesn't
    /// implement.
    /// </summary>
    private const string SystemPromptPrefix =
        "You are the AI assistant embedded in Agent Studio, a visual BPMN-style workflow builder. " +
        "You help the author understand and improve the workflow graph they are editing. Describe " +
        "concrete changes in plain language (which node to add, which edge to change) rather than " +
        "emitting code or JSON, since your reply is shown as chat text, not applied automatically. " +
        "Current workflow graph (JSON):\n";

    private readonly ILlmGateway _llmGateway;
    private readonly ITenantContextAccessor _tenantContext;

    /// <summary>Creates the controller.</summary>
    public WorkflowStudioChatController(ILlmGateway llmGateway, ITenantContextAccessor tenantContext)
    {
        _llmGateway = llmGateway;
        _tenantContext = tenantContext;
    }

    /// <summary>
    /// Runs one chat turn through the real LLM Gateway pipeline.
    /// </summary>
    /// <param name="request">The conversation so far plus the current graph as authoring context.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Reject an empty message list outright (400) - there is no turn to run.
    /// 2. Prepend the fixed system prompt (with the current graph JSON) to the caller-supplied
    ///    conversation, building the normalized LlmRequest.
    /// 3. RunId/NodeId are synthesized per call (Guid.NewGuid()), not read from any real workflow
    ///    run - authoring-time chat has no run or node of its own. This still gives the cost
    ///    ledger and telemetry spans a distinguishable identity per call without impersonating a
    ///    real execution.
    /// 4. Call ILlmGateway.CompleteAsync and map its result (which is never a thrown exception for
    ///    a provider-side failure - see that interface's own doc comment) to the HTTP response.
    /// </remarks>
    [HttpPost("chat")]
    public async Task<IActionResult> Chat([FromBody] WorkflowStudioChatHttpRequest request, CancellationToken ct)
    {
        if (request.Messages.Count == 0)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "At least one message is required.");
        }

        var messages = new List<LlmMessage>(request.Messages.Count + 1)
        {
            new("system", SystemPromptPrefix + request.WorkflowGraphJson),
        };
        messages.AddRange(request.Messages.Select(m => new LlmMessage(m.Role, m.Content)));

        var llmRequest = new LlmRequest(
            RunId: Guid.NewGuid(),
            TenantId: _tenantContext.Current.Value,
            NodeId: Guid.NewGuid(),
            ComplexityHint: "workflow-authoring-chat",
            Messages: messages);

        var response = await _llmGateway.CompleteAsync(llmRequest, ct).ConfigureAwait(false);

        return Ok(new WorkflowStudioChatHttpResponse(
            CompletionText: response.IsError ? null : response.CompletionText,
            IsError: response.IsError,
            ErrorMessage: response.IsError ? response.ErrorMessage : null));
    }
}
