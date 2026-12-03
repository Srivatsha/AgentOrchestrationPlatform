// File: LlmGatewayClientAdapter.cs
// Composes the Agent Harness's own port (ILlmClient, Application/Interfaces/ILlmClient.cs -
// "this component's own Application port, method-for-method identical to §9's
// ILlmGateway.CompleteAsync, that whatever composition root wires this component up... adapts the
// real ILlmGateway onto") with the real, already-Approved
// AgentPlatform.LlmGateway.Application.Interfaces.ILlmGateway - this is precisely the adapter that
// chunk's own file header predicted this chunk would need to write, and this chunk's own SKILL.md
// flags explicitly ("check whether Harness's mirrored ports need a thin adapter here too").
//
// Two field-shape reconciliations, both one-way and lossless in the direction that matters:
// 1. Harness's LlmRequest.NodeId is a plain workflow graph node id (string, e.g. "validate"); the
//    Gateway's own LlmRequest.NodeId is a Guid (attached to its emitted telemetry span). Since
//    there is no natural Guid for a graph node id, this adapter derives one deterministically through the
//    shared LlmGateway.Domain.NodeKey function (an MD5-based name-based Guid, never copied here, because the Web API Gateway
//    must derive the identical key to find a step's cost ledger rows, RFC 4122 ยง4.3 style) so the SAME node id always maps to the SAME
//    Guid across every call in a run - telemetry spans for the same node stay joinable - without
//    ever needing a lookup table or a schema change to either component.
// 2. harness.turn's LlmRequest carries a flat PromptText - it is wrapped as a single "user"
//    LlmMessage, exactly as before. An agent run's LlmRequest carries typed role Messages (amended
//    2026-11-12, build-agent-tool-calling): they map one-to-one onto the Gateway's typed LlmMessage list
//    (system, user, assistant with tool calls, tool with its call id), and the offered tool schemas
//    become typed LlmToolDefinitions, so a provider adapter sees separate roles and never one string.
//
// SCOPE MISMATCH (found running this chunk's own replay test against the real, composed pipeline
// for the first time - exactly the kind of integration-seam defect this chunk's own tests exist to
// catch): the real, already-Approved LlmGateway.Infrastructure registers ILlmGateway as Scoped
// (it ultimately depends on a per-request-scoped EF Core DbContext for cost-ledger writes), while
// this component's own INodeExecutor/NodeExecutionActivity/IAgentHarness graph is registered
// Singleton (DTF's classic TaskHubWorker.AddTaskActivities/AddTaskOrchestrations takes concrete,
// process-lifetime instances, not per-invocation factories - see
// AgentRunnerInfrastructureServiceCollectionExtensions.AddAgentRunnerWorkerHost). Constructor-
// injecting ILlmGateway directly here would be a captive-dependency bug (a singleton holding a
// scoped service past the scope that created it) - ASP.NET Core's own ValidateOnBuild correctly
// refuses to start the host over exactly this. Resolved the standard way a singleton safely
// consumes a scoped dependency: via IServiceScopeFactory, creating and disposing a fresh scope
// around each individual CompleteAsync call, never holding the scoped ILlmGateway instance itself
// longer than one call.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using HarnessModels = AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Interfaces;
using GatewayDtos = AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.LlmGateway.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Adapts the Agent Harness's own <see cref="ILlmClient"/> port onto the real <see cref="ILlmGateway"/>.</summary>
public sealed class LlmGatewayClientAdapter : ILlmClient
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IRunAttributionReader? _attribution;

    /// <summary>Creates the adapter over a scope factory - see this file's own header for why the scoped <see cref="ILlmGateway"/> is never constructor-injected directly into this singleton.</summary>
    /// <param name="scopeFactory">Used to create one fresh DI scope per <see cref="CompleteAsync"/> call.</param>
    /// <param name="attribution">Looks up the run's project and starter (usage attribution and the project's provider key); the host always supplies it. Null (tests that do not exercise attribution) means calls carry no project or user.</param>
    public LlmGatewayClientAdapter(IServiceScopeFactory scopeFactory, IRunAttributionReader? attribution = null)
    {
        _scopeFactory = scopeFactory;
        _attribution = attribution;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Create a fresh DI scope for this call only (see this file's own header for why) and
    ///    resolve the real, scoped ILlmGateway from it.
    /// 1b. Look up the run's project (its workflow's project) and starting user by RunId and tenant, cached per run.
    ///    This runs inside a node-execution ACTIVITY (never in replayed orchestration code), reading only platform
    ///    rows. The Gateway uses the project to choose the project's provider key and records project and user
    ///    on the cost ledger row. A failed lookup fails the call: silently dropping to "no project" could send
    ///    the call out under the tenant default key.
    /// 2. Map the Harness's request into the Gateway's chat-shaped LlmRequest, with a deterministic node Guid (see this
    ///    file's own header): typed role messages when the Harness supplied them (agent runs), otherwise the flat prompt as
    ///    one user message (harness.turn and context compaction). Tool schemas become typed tool definitions.
    /// 3. Call the real ILlmGateway.CompleteAsync - the full pipeline (redaction, routing, rate
    ///    limiting, circuit breaking, budget enforcement, telemetry) runs for real here.
    ///    The request also carries the optional model alias and the offered tool schemas (agent
    ///    runs); both are null/empty for harness.turn, which therefore sends exactly what it always did.
    /// 4. Map the Gateway's normalized response back onto the Harness's own LlmResponse shape -
    ///    RawToolCallPayload carries the Gateway's tool calls (null when the model answered in text,
    ///    and always null for a request that offered no tools), and a failed call carries its message
    ///    in ErrorMessage so an agent run can tell it from an empty answer.
    /// 5. The scope (and its scoped ILlmGateway/DbContext) is disposed when this method returns,
    ///    via the `await using` block - never held past this one call.
    /// </remarks>
    public async Task<HarnessModels.LlmResponse> CompleteAsync(HarnessModels.LlmRequest request, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var llmGateway = scope.ServiceProvider.GetRequiredService<ILlmGateway>();

        var attribution = _attribution is null
            ? RunAttribution.None
            : await _attribution.GetAsync(request.TenantId, request.RunId, ct).ConfigureAwait(false);

        var gatewayRequest = new GatewayDtos.LlmRequest(
            RunId: request.RunId,
            TenantId: request.TenantId,
            NodeId: NodeKey.FromNodeId(request.NodeId),
            ComplexityHint: request.Metadata.TryGetValue("complexity", out var complexity) ? complexity : "classification",
            Messages: request.Messages is { Count: > 0 } typed ? typed.Select(ToGatewayMessage).ToArray() : new[] { new GatewayDtos.LlmMessage("user", request.PromptText) },
            ModelAlias: string.IsNullOrWhiteSpace(request.ModelAlias) ? null : request.ModelAlias,
            ToolSchemas: request.ToolSchemas.Count > 0 ? request.ToolSchemas : null,
            ProjectId: attribution.ProjectId,
            UserId: attribution.UserId)
        {
            Tools = request.ToolSchemas.Count > 0 ? request.ToolSchemas.Select(ToToolDefinition).ToArray() : null
        };

        var gatewayResponse = await llmGateway.CompleteAsync(gatewayRequest, ct).ConfigureAwait(false);

        return ToHarnessResponse(request, gatewayResponse);
    }

    /// <summary>Maps a Harness typed message onto the Gateway's typed message.</summary>
    /// <param name="message">The Harness message.</param>
    /// <returns>The Gateway message with the same role, content, tool calls and call id.</returns>
    /// <exception cref="ArgumentOutOfRangeException">When the role is not one of the four known roles.</exception>
    private static GatewayDtos.LlmMessage ToGatewayMessage(HarnessModels.PromptMessage message) => message.Role switch
    {
        HarnessModels.PromptMessageRole.System => new GatewayDtos.LlmMessage(GatewayDtos.LlmMessageRoles.System, message.Content),
        HarnessModels.PromptMessageRole.User => new GatewayDtos.LlmMessage(GatewayDtos.LlmMessageRoles.User, message.Content),
        HarnessModels.PromptMessageRole.Assistant => new GatewayDtos.LlmMessage(
            GatewayDtos.LlmMessageRoles.Assistant,
            message.Content,
            ToolCalls: message.ToolCalls?.Select(c => new GatewayDtos.LlmToolCall(c.ToolCallId, c.ToolName, c.ArgumentsJson)).ToArray()),
        HarnessModels.PromptMessageRole.Tool => new GatewayDtos.LlmMessage(
            GatewayDtos.LlmMessageRoles.Tool, message.Content, ToolCallId: message.ToolCallId, IsToolError: message.IsToolError),
        _ => throw new ArgumentOutOfRangeException(nameof(message), "Unknown prompt message role.")
    };

    /// <summary>Builds a typed tool definition from one offered tool schema document.</summary>
    /// <param name="schemaJson">JSON <c>{ name, description, input_schema }</c>, built by the executor from the pinned tool version.</param>
    /// <returns>The typed definition.</returns>
    /// <exception cref="InvalidOperationException">When the document has no name or a non-object input_schema (the executor builds both, so this only guards a caller that bypassed it).</exception>
    private static GatewayDtos.LlmToolDefinition ToToolDefinition(string schemaJson)
    {
        using var document = System.Text.Json.JsonDocument.Parse(schemaJson);
        var root = document.RootElement;
        var name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
        var description = root.TryGetProperty("description", out var d) ? d.GetString() : null;
        if (string.IsNullOrEmpty(name))
        {
            throw new InvalidOperationException("A tool schema needs a name.");
        }

        // A schema document with no input_schema offers a tool that takes no arguments; one with a non-object input_schema is refused.
        var inputSchema = "{\"type\":\"object\",\"properties\":{}}";
        if (root.TryGetProperty("input_schema", out var schema))
        {
            inputSchema = schema.ValueKind == System.Text.Json.JsonValueKind.Object
                ? schema.GetRawText()
                : throw new InvalidOperationException("A tool schema's input_schema must be a JSON object.");
        }

        return new GatewayDtos.LlmToolDefinition(name, description ?? string.Empty, inputSchema);
    }

    /// <summary>Maps the Gateway's response onto the Harness's.</summary>
    /// <param name="request">The Harness request (tools offered or not decides whether tool calls are carried).</param>
    /// <param name="gatewayResponse">The Gateway response.</param>
    /// <returns>The Harness response.</returns>
    private static HarnessModels.LlmResponse ToHarnessResponse(HarnessModels.LlmRequest request, GatewayDtos.LlmResponse gatewayResponse)
    {
        return new HarnessModels.LlmResponse(
            AssistantText: gatewayResponse.IsError ? null : gatewayResponse.CompletionText,
            RawToolCallPayload: gatewayResponse.IsError || request.ToolSchemas.Count == 0 ? null : gatewayResponse.ToolCallsJson,
            Usage: new HarnessModels.TokenUsage(
                gatewayResponse.PromptTokens, gatewayResponse.CompletionTokens, gatewayResponse.CacheReadTokens, gatewayResponse.CacheWriteTokens, gatewayResponse.CostUsd),
            BudgetExceeded: gatewayResponse.BudgetStatus != BudgetStatus.Ok,
            ErrorMessage: gatewayResponse.IsError ? (gatewayResponse.ErrorMessage ?? "The LLM call failed.") : null);
    }
}
