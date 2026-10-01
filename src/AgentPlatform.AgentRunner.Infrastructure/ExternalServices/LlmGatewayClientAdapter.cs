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
//    there is no natural Guid for a graph node id, this adapter derives one deterministically (an
//    MD5-based name-based Guid, RFC 4122 ยง4.3 style) so the SAME node id always maps to the SAME
//    Guid across every call in a run - telemetry spans for the same node stay joinable - without
//    ever needing a lookup table or a schema change to either component.
// 2. Harness's LlmRequest carries a flat PromptText, not a role-tagged message list - it is
//    wrapped as a single "user" LlmMessage, since IPromptAssembler has already produced the final,
//    fully-assembled prompt text by the time it reaches ILlmClient (see IPromptAssembler's own
//    Steps text: "stable content first, volatile content last").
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

using System.Security.Cryptography;
using System.Text;

using HarnessModels = AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Interfaces;
using GatewayDtos = AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Adapts the Agent Harness's own <see cref="ILlmClient"/> port onto the real <see cref="ILlmGateway"/>.</summary>
public sealed class LlmGatewayClientAdapter : ILlmClient
{
    private readonly IServiceScopeFactory _scopeFactory;

    /// <summary>Creates the adapter over a scope factory - see this file's own header for why the scoped <see cref="ILlmGateway"/> is never constructor-injected directly into this singleton.</summary>
    /// <param name="scopeFactory">Used to create one fresh DI scope per <see cref="CompleteAsync"/> call.</param>
    public LlmGatewayClientAdapter(IServiceScopeFactory scopeFactory)
    {
        _scopeFactory = scopeFactory;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Create a fresh DI scope for this call only (see this file's own header for why) and
    ///    resolve the real, scoped ILlmGateway from it.
    /// 2. Map the Harness's flat-prompt request into the Gateway's chat-shaped LlmRequest, with a
    ///    deterministic node Guid (see this file's own header).
    /// 3. Call the real ILlmGateway.CompleteAsync - the full pipeline (redaction, routing, rate
    ///    limiting, circuit breaking, budget enforcement, telemetry) runs for real here.
    /// 4. Map the Gateway's normalized response back onto the Harness's own LlmResponse shape -
    ///    RawToolCallPayload is left null, since this chunk's sample workflow's Harness nodes
    ///    never invoke a tool mid-turn (see ToolkitInvokerAdapter.cs's own header for the parallel
    ///    IToolInvoker adapter this component still ships for completeness).
    /// 5. The scope (and its scoped ILlmGateway/DbContext) is disposed when this method returns,
    ///    via the `await using` block - never held past this one call.
    /// </remarks>
    public async Task<HarnessModels.LlmResponse> CompleteAsync(HarnessModels.LlmRequest request, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var llmGateway = scope.ServiceProvider.GetRequiredService<ILlmGateway>();

        var gatewayRequest = new GatewayDtos.LlmRequest(
            RunId: request.RunId,
            TenantId: request.TenantId,
            NodeId: DeriveDeterministicNodeGuid(request.NodeId),
            ComplexityHint: request.Metadata.TryGetValue("complexity", out var complexity) ? complexity : "classification",
            Messages: new[] { new GatewayDtos.LlmMessage("user", request.PromptText) });

        var gatewayResponse = await llmGateway.CompleteAsync(gatewayRequest, ct).ConfigureAwait(false);

        return new HarnessModels.LlmResponse(
            AssistantText: gatewayResponse.IsError ? null : gatewayResponse.CompletionText,
            RawToolCallPayload: null,
            Usage: new HarnessModels.TokenUsage(gatewayResponse.PromptTokens, gatewayResponse.CompletionTokens),
            BudgetExceeded: gatewayResponse.BudgetStatus != BudgetStatus.Ok);
    }

    /// <summary>Derives a stable, name-based <see cref="Guid"/> from a graph node id, so the same node always maps to the same Gateway-side telemetry identity.</summary>
    /// <param name="nodeId">The workflow graph node id.</param>
    /// <returns>A deterministic <see cref="Guid"/> derived from <paramref name="nodeId"/>'s UTF-8 bytes.</returns>
    private static Guid DeriveDeterministicNodeGuid(string nodeId)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(nodeId));
        return new Guid(hash);
    }
}
