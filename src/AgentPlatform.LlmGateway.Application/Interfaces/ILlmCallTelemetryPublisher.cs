// File: ILlmCallTelemetryPublisher.cs
// The Gateway-local telemetry port, for the same reason IPromptRedactor exists (see that file's
// header): Application may only reference its own Domain, so it cannot import
// AgentPlatform.Observability.Application.Interfaces.ILlmSpanEmitter or its LlmCallTelemetry DTO
// directly. Infrastructure/ExternalServices/ObservabilityLlmCallTelemetryPublisherAdapter
// implements this port by mapping GatewayCallTelemetry onto the real LlmCallTelemetry and
// delegating straight to an injected real ILlmSpanEmitter - per component-technical-specification.md
// §9 Step 6, this is the only place in the platform this chunk is allowed to emit LLM-call spans.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Gateway-local telemetry port. The shipped implementation delegates to
/// <c>AgentPlatform.Observability.Application.Interfaces.ILlmSpanEmitter</c> - see this file's
/// header for why this indirection exists.
/// </summary>
public interface ILlmCallTelemetryPublisher
{
    /// <summary>
    /// Publishes one LLM-call span. Never throws on account of a downstream exporter failing -
    /// fire-and-forget from this method's perspective, matching the real emitter's own guarantee.
    /// </summary>
    /// <param name="request">The request this call was made for (already redacted).</param>
    /// <param name="response">The response received (or the error result, if the call failed).</param>
    void Publish(LlmRequest request, LlmResponse response);
}
