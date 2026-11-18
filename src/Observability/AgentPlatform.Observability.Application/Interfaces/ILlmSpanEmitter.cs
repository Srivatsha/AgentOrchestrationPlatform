// File: ILlmSpanEmitter.cs
// The LLM-specific instrumentation port, per component-technical-specification.md §13.
// Deliberately not exposed to arbitrary callers - per this chunk's "Do not" list, LLM-call
// instrumentation is only ever wired up inside the LLM Gateway (build-llm-gateway), never
// inside a node executor or the Harness. This interface being separate from ITraceEnricher
// is the ISP application called out in that section's SOLID rationale.

using AgentPlatform.Observability.Application.Dtos;

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>Emits an LLM-call span in the OpenInference/OTel GenAI convention.</summary>
public interface ILlmSpanEmitter
{
    /// <summary>
    /// Builds and exports one OpenInference-shaped span describing a single LLM call.
    /// Never throws on account of a downstream exporter failing - export is
    /// fire-and-forget from this method's perspective.
    /// </summary>
    /// <param name="telemetry">The call's model, token, latency, cost, and content details.</param>
    /// <remarks>
    /// Steps:
    /// 1. Build a span carrying model ID, provider, token counts
    ///    (prompt/completion/total), latency, and cost - with the
    ///    prompt/response payloads themselves redacted per the same
    ///    IRedactionFilter policy the Gateway already applied outbound.
    /// 2. Tag the span with RunId/NodeId/TenantId, inherited from the
    ///    ambient trace context set by ITraceEnricher - never re-derived.
    /// 3. Hand off to every registered ITelemetryExporter; a failure in
    ///    one exporter must not block or delay the caller's response.
    /// </remarks>
    void EmitLlmCallSpan(LlmCallTelemetry telemetry);
}
