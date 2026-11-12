// File: the Harness-side shape of component-technical-specification.md §9's LlmRequest - the
// spec fixes ILlmProviderClient/IModelRoutingPolicy/ILlmGateway's method signatures around this
// type and calls out one required field explicitly ("Read the calling node's declared
// complexity hint... from LlmRequest.Metadata"), without spelling out every property. This is
// this chunk's own definition of the request it sends through ILlmClient - build-llm-gateway's
// own chunk is free to define its identically-named, identically-shaped LlmRequest on its own
// side of the ILlmGateway boundary; the two are reconciled at whatever composition root wires
// ILlmClient to the real Gateway (build-agent-runner-executor's integration point).

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// A normalized LLM completion request, as sent through <see cref="Interfaces.ILlmClient"/>.
/// </summary>
/// <param name="RunId">The orchestration run this call belongs to, for telemetry/budget tagging.</param>
/// <param name="NodeId">The graph node this call belongs to.</param>
/// <param name="TenantId">The owning tenant, for per-tenant routing and budget enforcement at the Gateway.</param>
/// <param name="PromptText">
/// The fully assembled prompt text, in the stable-first/volatile-last order <see cref="Interfaces.IPromptAssembler"/> produced.
/// </param>
/// <param name="ToolSchemas">The tool schemas available to the model for this call.</param>
/// <param name="Metadata">
/// Routing hints for <c>IModelRoutingPolicy</c> — notably a <c>"complexity"</c> key
/// (e.g. <c>"classification"</c> vs <c>"deep-reasoning"</c>) per §9's own documented read of this field.
/// </param>
/// <param name="ModelAlias">Optional logical model alias (agent runs). The LLM Gateway's routing resolves it; null means the tenant default route.</param>
public sealed record LlmRequest(
    Guid RunId,
    string NodeId,
    Guid TenantId,
    string PromptText,
    IReadOnlyList<string> ToolSchemas,
    IReadOnlyDictionary<string, string> Metadata,
    string? ModelAlias = null);
