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
    /// Updated 2026-11-01, per the user's own request: "based on the chat box, ai should be able
    /// to build/edit/update the workflow nodes." The model is now taught a structured
    /// "workflow-operations" fenced-JSON-block format it may emit ALONGSIDE its own plain-language
    /// explanation - Console's aiWorkflowEditParser.ts (parseAiWorkflowEditBlock) extracts and
    /// validates that exact block, applying it as one atomic, undoable graph change only if every
    /// operation in it checks out; an invalid or absent block never touches the graph. This prompt
    /// is the one place that schema is documented in prose for the model - keep it in sync with
    /// AiGraphOperation's own TypeScript shape if either changes.
    /// </summary>
    private const string SystemPromptPrefix =
        "You are the AI assistant embedded in Agent Studio, a visual BPMN-style workflow builder. " +
        "You help the author understand, improve, and directly edit the workflow graph they are " +
        "editing.\n\n" +
        "Be concise. This is a chat panel, not a document: 1-3 short sentences per reply is usually " +
        "enough. Never restate the whole graph, never re-list every node/edge you're not touching, " +
        "and never repeat in prose what the operations block below already shows. Only go longer " +
        "than a few sentences if the author explicitly asks for a detailed explanation or a full " +
        "design walkthrough.\n\n" +
        "When the author asks a question or wants an explanation, just answer in plain language.\n\n" +
        "When the author asks you to add, change, remove, or rewire something concrete, do BOTH of " +
        "these: (1) give a SHORT plain-language summary of what you're changing (one or two " +
        "sentences - the operations block is the detail, your sentence is just the headline), and " +
        "(2) append a fenced code block tagged exactly \"workflow-operations\" containing a JSON " +
        "array of operations, using EXACTLY this shape (omit fields you don't need):\n" +
        "```workflow-operations\n" +
        "[\n" +
        "  { \"op\": \"add_node\", \"nodeId\": \"validate_input\", \"nodeType\": \"decision\", \"displayName\": \"Input valid?\" },\n" +
        "  { \"op\": \"add_edge\", \"fromNodeId\": \"start\", \"toNodeId\": \"validate_input\", \"conditionType\": \"Always\" },\n" +
        "  { \"op\": \"update_node\", \"nodeId\": \"start\", \"displayName\": \"Start\", \"properties\": { \"Key\": \"Value\" } },\n" +
        "  { \"op\": \"remove_node\", \"nodeId\": \"old_node_id\" },\n" +
        "  { \"op\": \"remove_edge\", \"edgeId\": \"e-start-old_node_id-1\" },\n" +
        "  { \"op\": \"set_start_node\", \"nodeId\": \"validate_input\" }\n" +
        "]\n" +
        "```\n" +
        "Rules for that block:\n" +
        "- nodeId values for NEW nodes must be short, lowercase, snake_case, and not already appear in the current graph JSON below.\n" +
        "- nodeType must be exactly one of the available node types listed below - never invent one.\n" +
        "- fromNodeId/toNodeId/nodeId on an edit/remove operation must reference an id that already exists in the graph OR was added earlier in this SAME operations array.\n" +
        "- conditionType is one of \"Always\", \"OnSuccess\", \"OnFailure\" - omit it to default to \"Always\".\n" +
        "- update_node's properties MERGE into the node's existing properties - only include keys you're actually changing.\n" +
        "- Only emit operations for the specific change the author asked for - do not restate the whole graph.\n" +
        "- If the author is only asking a question, omit the workflow-operations block entirely - do not emit an empty one.\n\n" +
        "Available node types:\n";

    /// <summary>Appended after the available-node-types list, before the graph JSON itself.</summary>
    private const string SystemPromptGraphSectionHeader = "\nCurrent workflow graph (JSON):\n";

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
    /// 2. Prepend the system prompt - the fixed instructions/operations-format schema, the
    ///    caller-supplied available-node-types description (or an explicit "none supplied" marker
    ///    that also tells the model not to propose an operations block), and the current graph
    ///    JSON - to the caller-supplied conversation, building the normalized LlmRequest.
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

        var nodeTypesSection = string.IsNullOrWhiteSpace(request.AvailableNodeTypesDescription)
            ? "(none supplied this turn - do not propose a workflow-operations block)"
            : request.AvailableNodeTypesDescription;

        var systemPrompt = SystemPromptPrefix + nodeTypesSection + SystemPromptGraphSectionHeader + request.WorkflowGraphJson;

        var messages = new List<LlmMessage>(request.Messages.Count + 1)
        {
            new("system", systemPrompt),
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
