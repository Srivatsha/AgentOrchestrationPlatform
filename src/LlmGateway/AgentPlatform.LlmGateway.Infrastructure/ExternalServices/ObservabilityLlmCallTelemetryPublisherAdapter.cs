// File: ObservabilityLlmCallTelemetryPublisherAdapter.cs
// The concrete ILlmCallTelemetryPublisher - maps a completed LlmRequest/LlmResponse pair onto the
// real AgentPlatform.Observability.Application.Dtos.LlmCallTelemetry and hands off to the real,
// DI-registered ILlmSpanEmitter. Per component-technical-specification.md §9 Step 6 and §13's own
// Do-not list, this is the ONLY class in the platform allowed to call EmitLlmCallSpan - no node
// executor or Harness code emits LLM spans itself.
//
// Note on redaction: LlmGatewayService already redacts every message's Content via IPromptRedactor
// before this adapter ever sees the request/response (see LlmGatewayService.CompleteAsync Step 1),
// and ILlmSpanEmitter's own contract independently redacts again on the way into the span
// ("the prompt/response payloads themselves redacted per the same IRedactionFilter policy the
// Gateway already applied outbound") - this satisfies §9's Step 1/Step 6 double-redaction
// requirement without this adapter needing to redact a third time itself.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;

using ObservabilityDtos = AgentPlatform.Observability.Application.Dtos;
using ObservabilityValueObjects = AgentPlatform.Observability.Domain.ValueObjects;
using ObservabilityInterfaces = AgentPlatform.Observability.Application.Interfaces;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Maps Gateway-local request/response pairs onto the real, shared
/// <see cref="ObservabilityDtos.LlmCallTelemetry"/> shape and hands off to the real
/// <see cref="ObservabilityInterfaces.ILlmSpanEmitter"/>.
/// </summary>
public sealed class ObservabilityLlmCallTelemetryPublisherAdapter : ILlmCallTelemetryPublisher
{
    private readonly ObservabilityInterfaces.ILlmSpanEmitter _spanEmitter;

    /// <summary>Creates the adapter over the real, shared span emitter.</summary>
    /// <param name="spanEmitter">
    /// The <c>ILlmSpanEmitter</c> registered by <c>AddObservability()</c> - see
    /// <see cref="ObservabilityPromptRedactorAdapter"/>'s header for the same required-composition-order note.
    /// </param>
    public ObservabilityLlmCallTelemetryPublisherAdapter(ObservabilityInterfaces.ILlmSpanEmitter spanEmitter)
    {
        _spanEmitter = spanEmitter;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build a real LlmCallTelemetry from the request's NodeId (converted from the Gateway's
    ///    plain Guid to Observability's strong NodeId type, which wraps a string - never
    ///    re-derived, the canonical string form of the same Guid the caller supplied) and the
    ///    response's model/provider/token/latency/cost fields.
    /// 2. Pass the already-redacted request/response text through unchanged - LlmGatewayService's
    ///    own Step 1 redaction already ran, and ILlmSpanEmitter redacts again per its own contract.
    /// 3. Hand off to the real emitter. Any exception the emitter itself might raise is the
    ///    emitter's own documented fire-and-forget responsibility, not re-caught here.
    /// </remarks>
    public void Publish(LlmRequest request, LlmResponse response)
    {
        var telemetry = new ObservabilityDtos.LlmCallTelemetry(
            NodeId: new ObservabilityValueObjects.NodeId(request.NodeId.ToString()),
            ModelId: response.ModelId,
            Provider: response.ProviderId,
            PromptTokens: response.PromptTokens,
            CompletionTokens: response.CompletionTokens,
            Latency: response.Latency,
            CostUsd: response.CostUsd,
            PromptText: string.Join("\n", request.Messages.Select(m => $"{m.Role}: {m.Content}")),
            CompletionText: response.CompletionText,
            IsError: response.IsError,
            ErrorMessage: response.ErrorMessage,
            ProjectId: request.ProjectId,
            UserId: request.UserId,
            ProviderKeyRef: response.ProviderKeyRef,
            RunId: request.RunId,
            TenantId: request.TenantId);

        _spanEmitter.EmitLlmCallSpan(telemetry);
    }
}
