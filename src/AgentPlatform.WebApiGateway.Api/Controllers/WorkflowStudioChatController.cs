// File: WorkflowStudioChatController.cs
// Backs Agent Studio's right-pane AI chat (merged into Console 2026-10-30, per the user's own
// "VS Code layout" spec: left nav, center canvas, right AI chat). Relays a chat turn through the
// real ILlmGateway pipeline (redaction -> routing -> rate limiting -> provider call -> budget
// accounting -> telemetry) - wired into this Gateway host for the first time by this change (see
// WebApiGatewayServiceCollectionExtensions.cs's own comment on AddObservability/AddLlmGateway).
//
// No LLM provider key was ever committed, and none is sourced from appsettings/env vars (see
// AddInMemoryProviderKeySecretStore's call site) - a real key is instead set locally via
// `dotnet user-secrets set "LlmProviderKeys:anthropic" "<key>"`, read at Gateway startup. Without
// one configured, a chat request genuinely fails at the key-fetch step, surfaced honestly as
// WorkflowStudioChatHttpResponse { IsError: true, ErrorMessage: "No API key configured..." } -
// this endpoint never fabricates a completion to paper over that gap, with or without a key set.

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
    /// <summary>Added 2026-10-31: picks a real ComplexityHint per turn from the conversation's own
    /// content, instead of a single fixed hint for every chat message regardless of how simple or
    /// involved the request actually is - see that interface's own header for why this caller
    /// specifically needs one.</summary>
    private readonly IPromptComplexityClassifier _complexityClassifier;

    /// <summary>Creates the controller.</summary>
    public WorkflowStudioChatController(ILlmGateway llmGateway, ITenantContextAccessor tenantContext, IPromptComplexityClassifier complexityClassifier)
    {
        _llmGateway = llmGateway;
        _tenantContext = tenantContext;
        _complexityClassifier = complexityClassifier;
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
    /// 2a. Classify the resulting conversation via IPromptComplexityClassifier - a short, narrow
    ///    request (e.g. "rename this node") routes to the cheap/fast tier; a longer or structurally
    ///    involved request (e.g. "redesign this workflow to handle three failure branches"), or a
    ///    conversation already carrying a lot of context (a large embedded graph, a long thread),
    ///    routes to the frontier tier - both tiers, and which real model backs each, are entirely a
    ///    LlmRouting:DefaultChainsByComplexityHint config change (appsettings), never a code change.
    /// 3. RunId is an honest null - authoring-time chat has no real workflow run, and a synthesized
    ///    Guid.NewGuid() previously stood in for one, which genuinely broke once a real LLM call
    ///    succeeded far enough to reach observability.CostLedger's RunId foreign key (fixed
    ///    2026-10-31 by making that column nullable - see
    ///    0019_Observability_CostLedgerRunIdNullable.sql's own header). NodeId is still synthesized
    ///    per call, since it only tags a telemetry span (no FK depends on it).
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

        var complexityHint = _complexityClassifier.Classify(messages);

        var llmRequest = new LlmRequest(
            RunId: null,
            TenantId: _tenantContext.Current.Value,
            NodeId: Guid.NewGuid(),
            ComplexityHint: complexityHint,
            Messages: messages);

        var response = await _llmGateway.CompleteAsync(llmRequest, ct).ConfigureAwait(false);

        return Ok(new WorkflowStudioChatHttpResponse(
            CompletionText: response.IsError ? null : response.CompletionText,
            IsError: response.IsError,
            ErrorMessage: response.IsError ? response.ErrorMessage : null));
    }
}
