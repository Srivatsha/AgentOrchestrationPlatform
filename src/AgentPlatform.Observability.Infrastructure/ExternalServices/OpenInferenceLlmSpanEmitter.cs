// File: OpenInferenceLlmSpanEmitter.cs
// Concrete ILlmSpanEmitter. Reads RunId/TenantId from ambient Activity baggage (set by
// ActivityTraceEnricher earlier in the same run) rather than accepting them as
// parameters - per component-technical-specification.md §13: "Tag the span with
// RunId/NodeId/TenantId, inherited from the ambient trace context set by
// ITraceEnricher - never re-derived." NodeId is the one exception: it varies per call
// within the same run, so it arrives on LlmCallTelemetry instead (see that file's
// header for the reasoning). Per this chunk's "Do not" list, this class - reached only
// through ILlmSpanEmitter - is the sole place LLM-call spans are ever built; nothing
// here is reachable from a node executor directly.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Dtos;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// <see cref="ILlmSpanEmitter"/> implementation that builds an OpenInference/OTel
/// GenAI-convention span for a single LLM call and fans it out to every registered
/// LLM-span exporter.
/// </summary>
public sealed class OpenInferenceLlmSpanEmitter : ILlmSpanEmitter
{
    private readonly IRedactionFilter _redactionFilter;
    private readonly IEnumerable<ITelemetryExporter> _llmSpanExporters;
    private readonly ILogger<OpenInferenceLlmSpanEmitter> _logger;

    /// <summary>
    /// Creates the emitter.
    /// </summary>
    /// <param name="redactionFilter">
    /// The same redaction policy the Gateway applies outbound - shared code, not a
    /// second implementation, per this chunk's Definition of Done.
    /// </param>
    /// <param name="llmSpanExporters">The exporters registered for LLM spans, keyed as "llm".</param>
    /// <param name="logger">Used to report missing ambient context and exporter failures.</param>
    public OpenInferenceLlmSpanEmitter(
        IRedactionFilter redactionFilter,
        [FromKeyedServices("llm")] IEnumerable<ITelemetryExporter> llmSpanExporters,
        ILogger<OpenInferenceLlmSpanEmitter> logger)
    {
        _redactionFilter = redactionFilter;
        _llmSpanExporters = llmSpanExporters;
        _logger = logger;
    }

    /// <summary>
    /// Builds and exports one OpenInference-shaped span describing a single LLM call.
    /// </summary>
    /// <param name="telemetry">The call's model, token, latency, cost, and content details.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read RunId/TenantId off the ambient Activity's baggage (attached earlier
    ///    in this run by ActivityTraceEnricher.EnrichCurrentTrace) - if there's no
    ///    ambient Activity or the baggage is missing, log a warning and tag the
    ///    span "unknown" rather than throwing; a missing correlation ID should
    ///    never fail the LLM call itself.
    /// 2. Redact the prompt/completion text through IRedactionFilter - the same
    ///    filter type the Gateway uses for its own outbound redaction, applied
    ///    again here so a recorded span can never carry unredacted content even
    ///    if the caller forgot to redact before sending it outbound.
    /// 3. Build the span's attributes using OpenInference/OTel GenAI-convention
    ///    keys (llm.model_name, llm.provider, llm.token_count.*, llm.latency_ms,
    ///    llm.cost_usd, input.value/output.value for the redacted content).
    /// 4. Fan the resulting TelemetrySpanRecord out, fire-and-forget, to every
    ///    registered LLM-span exporter.
    /// </remarks>
    public void EmitLlmCallSpan(LlmCallTelemetry telemetry)
    {
        var activity = Activity.Current;
        var runId = activity?.GetBaggageItem("run.id");
        var tenantId = activity?.GetBaggageItem("tenant.id");

        if (runId is null || tenantId is null)
        {
            _logger.LogWarning(
                "EmitLlmCallSpan for node {NodeId} found no ambient run/tenant baggage - was ITraceEnricher.EnrichCurrentTrace called at this run's entry point? Tagging the span 'unknown'.",
                telemetry.NodeId);
        }

        var redactedPrompt = _redactionFilter.Redact(telemetry.PromptText);
        var redactedCompletion = _redactionFilter.Redact(telemetry.CompletionText);

        var attributes = new Dictionary<string, string>
        {
            ["llm.model_name"] = telemetry.ModelId,
            ["llm.provider"] = telemetry.Provider,
            ["llm.token_count.prompt"] = telemetry.PromptTokens.ToString(),
            ["llm.token_count.completion"] = telemetry.CompletionTokens.ToString(),
            ["llm.token_count.total"] = telemetry.TotalTokens.ToString(),
            ["llm.latency_ms"] = telemetry.Latency.TotalMilliseconds.ToString("F2"),
            ["llm.cost_usd"] = telemetry.CostUsd.ToString("F6"),
            ["input.value"] = redactedPrompt,
            ["output.value"] = redactedCompletion,
            ["run.id"] = runId ?? "unknown",
            ["tenant.id"] = tenantId ?? "unknown",
            ["node.id"] = telemetry.NodeId.ToString(),
        };

        if (telemetry.IsError && telemetry.ErrorMessage is not null)
        {
            attributes["error.message"] = _redactionFilter.Redact(telemetry.ErrorMessage);
        }

        var record = new TelemetrySpanRecord(
            TraceId: activity?.TraceId.ToString() ?? Guid.NewGuid().ToString("N"),
            SpanId: Guid.NewGuid().ToString("N"),
            SpanName: "llm.call",
            SpanKind: "llm",
            StartTimeUtc: DateTimeOffset.UtcNow - telemetry.Latency,
            Duration: telemetry.Latency,
            IsError: telemetry.IsError,
            Attributes: attributes);

        FireAndForgetDispatcher.Dispatch(_llmSpanExporters, record, _logger);
    }
}
