// File: OpenInferenceLlmSpanEmitter.cs
// Concrete ILlmSpanEmitter. Reads RunId/TenantId from the call itself (set by the LLM Gateway adapter from
// the request) and falls back to the platform ids tagged on the ambient span chain (set by ActivityTraceEnricher or
// the Runner earlier in the same run; never baggage, see security control T1) - per component-technical-specification.md section 13: "Tag the span with RunId/NodeId/TenantId,
// inherited from the ambient trace context set by ITraceEnricher - never re-derived." NodeId arrives on
// LlmCallTelemetry because it varies per call within the same run. Per this chunk's "Do not" list, this
// class - reached only through ILlmSpanEmitter - is the sole place LLM-call spans are ever built; nothing
// here is reachable from a node executor directly.
//
// build-opentelemetry: the span now ALSO exists as a real System.Diagnostics Activity on the platform
// ActivitySource (so any listener, the OpenTelemetry adapter or a test fake, receives it) and carries the
// OpenTelemetry GenAI attributes next to the original OpenInference ones. There is still ONE LLM telemetry
// path: this emitter. Prompt and response content is off by default (Observability:CaptureContent).

using System.Diagnostics;
using AgentPlatform.Observability.Application.Dtos;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// <see cref="ILlmSpanEmitter"/> implementation that builds an OpenInference + OTel GenAI span for a
/// single LLM call, records its metrics, and fans it out to every registered LLM-span exporter.
/// </summary>
public sealed class OpenInferenceLlmSpanEmitter : ILlmSpanEmitter
{
    private readonly IRedactionFilter _redactionFilter;
    private readonly IEnumerable<ITelemetryExporter> _llmSpanExporters;
    private readonly ILogger<OpenInferenceLlmSpanEmitter> _logger;
    private readonly bool _captureContent;
    private readonly TelemetryLabelGuard _labels = new();

    /// <summary>
    /// Creates the emitter.
    /// </summary>
    /// <param name="redactionFilter">
    /// The same redaction policy the Gateway applies outbound - shared code, not a
    /// second implementation, per this chunk's Definition of Done.
    /// </param>
    /// <param name="llmSpanExporters">The exporters registered for LLM spans, keyed as "llm".</param>
    /// <param name="logger">Used to report missing ambient context and exporter failures.</param>
    /// <param name="options">Bound Observability options; supplies the content-capture switch (off when absent).</param>
    public OpenInferenceLlmSpanEmitter(
        IRedactionFilter redactionFilter,
        [FromKeyedServices("llm")] IEnumerable<ITelemetryExporter> llmSpanExporters,
        ILogger<OpenInferenceLlmSpanEmitter> logger,
        IOptions<ObservabilityOptions>? options = null)
    {
        _redactionFilter = redactionFilter;
        _llmSpanExporters = llmSpanExporters;
        _logger = logger;
        _captureContent = options?.Value.CaptureContent ?? false;
    }

    /// <summary>
    /// Builds and exports one OpenInference-shaped span describing a single LLM call, and records its metrics.
    /// </summary>
    /// <param name="telemetry">The call's model, token, latency, cost, and content details.</param>
    /// <remarks>
    /// Steps:
    /// 1. Resolve RunId/TenantId: the values the caller supplied win; otherwise the platform tags on the ambient
    ///    span chain (read only to label this telemetry, never to decide access); otherwise "unknown" with a warning - a missing correlation id never fails the call.
    /// 2. Build the attributes: the original OpenInference keys, the OpenTelemetry GenAI keys, and the
    ///    platform keys (tenant, project, user, run, node, cost). The provider key reference is never
    ///    included. Prompt and completion text are included ONLY when content capture is on, and then
    ///    only after the shared redaction filter.
    /// 3. Start a real client Activity on the platform ActivitySource (a child of the ambient node span),
    ///    back-dated by the call latency, with the same attributes, so any listener receives it. Nothing
    ///    is created when nothing listens.
    /// 4. Record the token, cost and latency metrics with bounded tags only: the model and provider labels go through
    ///    TelemetryLabelGuard (id-shaped and capped, else "unknown"), so a caller-chosen string cannot create series.
    /// 5. Fan the TelemetrySpanRecord out, fire-and-forget, to every registered LLM-span exporter.
    /// </remarks>
    public void EmitLlmCallSpan(LlmCallTelemetry telemetry)
    {
        var ambient = Activity.Current;
        var runId = telemetry.RunId?.ToString() ?? AmbientTag(ambient, TelemetryAttributeNames.PlatformRunId);
        var tenantId = telemetry.TenantId?.ToString() ?? AmbientTag(ambient, TelemetryAttributeNames.PlatformTenantId);
        var modelLabel = _labels.Model(telemetry.ModelId);
        var providerLabel = _labels.Provider(telemetry.Provider);
        var modelAttribute = TelemetryLabelGuard.Attribute(telemetry.ModelId);

        if (runId is null || tenantId is null)
        {
            _logger.LogWarning(
                "EmitLlmCallSpan for node {NodeId} found no run/tenant on the call or the ambient span tags - was ITraceEnricher.EnrichCurrentTrace called at this run's entry point? Tagging the span 'unknown'.",
                telemetry.NodeId);
        }

        var attributes = new Dictionary<string, string>
        {
            [TelemetryAttributeNames.OpenInferenceSpanKind] = TelemetryAttributeNames.OpenInferenceSpanKindLlm,
            [TelemetryAttributeNames.OpenInferenceModelName] = modelAttribute,
            [TelemetryAttributeNames.OpenInferenceProvider] = TelemetryLabelGuard.Attribute(telemetry.Provider),
            [TelemetryAttributeNames.OpenInferencePromptTokens] = telemetry.PromptTokens.ToString(),
            [TelemetryAttributeNames.OpenInferenceCompletionTokens] = telemetry.CompletionTokens.ToString(),
            [TelemetryAttributeNames.OpenInferenceTotalTokens] = telemetry.TotalTokens.ToString(),
            [TelemetryAttributeNames.OpenInferenceLatencyMs] = telemetry.Latency.TotalMilliseconds.ToString("F2"),
            [TelemetryAttributeNames.OpenInferenceCostUsd] = telemetry.CostUsd.ToString("F6"),
            [TelemetryAttributeNames.GenAiOperationName] = TelemetryAttributeNames.GenAiOperationChat,
            [TelemetryAttributeNames.GenAiSystem] = TelemetryLabelGuard.Attribute(telemetry.Provider),
            [TelemetryAttributeNames.GenAiRequestModel] = modelAttribute,
            [TelemetryAttributeNames.GenAiResponseModel] = modelAttribute,
            [TelemetryAttributeNames.GenAiUsageInputTokens] = telemetry.PromptTokens.ToString(),
            [TelemetryAttributeNames.GenAiUsageOutputTokens] = telemetry.CompletionTokens.ToString(),
            [TelemetryAttributeNames.PlatformRunId] = runId ?? "unknown",
            [TelemetryAttributeNames.PlatformTenantId] = tenantId ?? "unknown",
            [TelemetryAttributeNames.PlatformNodeId] = telemetry.NodeId.ToString(),
            [TelemetryAttributeNames.PlatformCostUsd] = telemetry.CostUsd.ToString("F6"),
        };

        if (telemetry.ProjectId is { } projectId)
        {
            attributes[TelemetryAttributeNames.PlatformProjectId] = projectId.ToString();
        }

        if (telemetry.UserId is { } userId)
        {
            attributes[TelemetryAttributeNames.PlatformUserId] = userId.ToString();
        }

        if (_captureContent)
        {
            attributes[TelemetryAttributeNames.OpenInferenceInputValue] = _redactionFilter.Redact(telemetry.PromptText);
            attributes[TelemetryAttributeNames.OpenInferenceOutputValue] = _redactionFilter.Redact(telemetry.CompletionText);
        }

        if (telemetry.IsError && telemetry.ErrorMessage is not null)
        {
            attributes[TelemetryAttributeNames.ErrorMessage] = _redactionFilter.Redact(telemetry.ErrorMessage);
        }

        var startTime = DateTimeOffset.UtcNow - telemetry.Latency;
        string traceId;
        string spanId;
        using (var activity = PlatformTelemetry.Source.StartActivity(
            $"{TelemetryAttributeNames.GenAiOperationChat} {modelLabel}",
            ActivityKind.Client,
            ambient?.Context ?? default,
            tags: null,
            links: null,
            startTime: startTime))
        {
            if (activity is not null)
            {
                foreach (var pair in attributes)
                {
                    activity.SetTag(pair.Key, pair.Value);
                }

                // Numeric attributes are re-set with numeric types so backends index them as numbers.
                activity.SetTag(TelemetryAttributeNames.GenAiUsageInputTokens, telemetry.PromptTokens);
                activity.SetTag(TelemetryAttributeNames.GenAiUsageOutputTokens, telemetry.CompletionTokens);
                activity.SetTag(TelemetryAttributeNames.OpenInferencePromptTokens, telemetry.PromptTokens);
                activity.SetTag(TelemetryAttributeNames.OpenInferenceCompletionTokens, telemetry.CompletionTokens);
                activity.SetTag(TelemetryAttributeNames.OpenInferenceTotalTokens, telemetry.TotalTokens);
                activity.SetTag(TelemetryAttributeNames.PlatformCostUsd, (double)telemetry.CostUsd);

                if (telemetry.IsError)
                {
                    activity.SetStatus(ActivityStatusCode.Error, "LLM call failed");
                }

                activity.SetEndTime(startTime.UtcDateTime + telemetry.Latency);
            }

            traceId = activity?.TraceId.ToString() ?? ambient?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            spanId = activity?.SpanId.ToString() ?? Guid.NewGuid().ToString("N");
        }

        PlatformTelemetry.RecordLlmCall(
            tenantId ?? "unknown",
            telemetry.ProjectId?.ToString() ?? "none",
            telemetry.UserId?.ToString() ?? "none",
            modelLabel,
            providerLabel,
            telemetry.PromptTokens,
            telemetry.CompletionTokens,
            telemetry.CostUsd,
            telemetry.Latency,
            telemetry.IsError);

        var record = new TelemetrySpanRecord(
            TraceId: traceId,
            SpanId: spanId,
            SpanName: "llm.call",
            SpanKind: "llm",
            StartTimeUtc: startTime,
            Duration: telemetry.Latency,
            IsError: telemetry.IsError,
            Attributes: attributes);

        FireAndForgetDispatcher.Dispatch(_llmSpanExporters, record, _logger);
    }

    /// <summary>
    /// Reads a platform id from the tags of the ambient span or its parents, for labelling this telemetry only.
    /// </summary>
    /// <param name="start">The ambient activity, or null.</param>
    /// <param name="key">The tag name.</param>
    /// <returns>The tag value as text, or null when no span in the chain carries it.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk from the ambient span up through its in-process parents.
    /// 2. Return the first non-empty value of the tag. This value is never used to authorize anything.
    /// </remarks>
    private static string? AmbientTag(Activity? start, string key)
    {
        for (var a = start; a is not null; a = a.Parent)
        {
            if (a.GetTagItem(key)?.ToString() is { Length: > 0 } value)
            {
                return value;
            }
        }

        return null;
    }
}
