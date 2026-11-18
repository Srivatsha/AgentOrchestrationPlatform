// File: ObservabilityOptions.cs
// Binds to the "Observability" configuration section of whatever host wires this
// library up. This is the concrete, per-environment (and, via the documented
// extension seam in ObservabilityServiceCollectionExtensions, per-tenant-ready) knob
// behind the Security checklist item "Exporter destinations ... are configurable per
// tenant/environment" - values here decide *which* ITelemetryExporter implementation
// backs each of the two exporter groups, without ITraceEnricher/ILlmSpanEmitter ever
// changing.

namespace AgentPlatform.Observability.Infrastructure.DependencyInjection;

/// <summary>
/// Configuration for this library, bound from the "Observability" section of the
/// host's configuration.
/// </summary>
public sealed class ObservabilityOptions
{
    /// <summary>The configuration section name this type binds to.</summary>
    public const string SectionName = "Observability";

    /// <summary>
    /// The sample rate applied to non-error spans, in [0.0, 1.0]. Error spans always
    /// export regardless of this value - see AlwaysKeepErrorsSamplingPolicy.
    /// </summary>
    public double SampleRate { get; set; } = 1.0;

    /// <summary>
    /// Which <see cref="Application.Interfaces.ITelemetryExporter"/> kind backs general
    /// (non-LLM) trace spans: "File" (default; stands in locally for App Insights or
    /// Grafana/Tempo) or "Null" (discard - e.g. for a tenant not yet routed anywhere real).
    /// </summary>
    public string GeneralTraceExporter { get; set; } = "File";

    /// <summary>
    /// Which <see cref="Application.Interfaces.ITelemetryExporter"/> kind backs LLM
    /// spans: "File" (default; stands in locally for Arize or a self-hosted Phoenix,
    /// per the still-open data-residency decision) or "Null".
    /// </summary>
    public string LlmSpanExporter { get; set; } = "File";

    /// <summary>Destination file for the "File" general-trace exporter.</summary>
    public string GeneralTraceFilePath { get; set; } = "observability-logs/traces.jsonl";

    /// <summary>Destination file for the "File" LLM-span exporter.</summary>
    public string LlmSpanFilePath { get; set; } = "observability-logs/llm-spans.jsonl";

    /// <summary>
    /// The telemetry backend: "Otlp", "File" or "Null". Unset keeps the earlier behaviour, where the two
    /// per-group keys above decide. When set it wins: "File" writes both groups to files, "Null" discards
    /// both, and "Otlp" sends traces and metrics to the configured OTLP endpoint through the OpenTelemetry
    /// adapter (the record-based groups are then discarded, because the same spans reach the backend
    /// through the activity pipeline and would otherwise be exported twice). Selecting Otlp without an
    /// endpoint exports nothing and fails nothing.
    /// </summary>
    public string? Exporter { get; set; }

    /// <summary>
    /// Whether prompt and response text is attached to LLM spans (after redaction). Off by default; when
    /// off, no span, record or metric carries prompt or response content. HOST CONFIGURATION ONLY (appsettings or
    /// environment): no API, Console page or database setting can change it, and an architecture test checks that no code
    /// outside the Observability projects mentions it. When on, the host logs one value-free warning at startup.
    /// </summary>
    public bool CaptureContent { get; set; }

    /// <summary>OTLP settings, read by the OpenTelemetry adapter; ignored unless <see cref="Exporter"/> is "Otlp".</summary>
    public OtlpSettings Otlp { get; set; } = new();

    /// <summary>Trace-context propagation settings.</summary>
    public PropagationSettings Propagation { get; set; } = new();

    /// <summary>
    /// Returns the type name only. This class holds OTLP headers (an api key), so it must never render its values:
    /// anything that logs or formats the options object gets no secret.
    /// </summary>
    /// <returns>The constant text "ObservabilityOptions".</returns>
    public override string ToString() => nameof(ObservabilityOptions);

    /// <summary>Trace-context propagation settings (security control T4).</summary>
    public sealed class PropagationSettings
    {
        /// <summary>
        /// Comma-separated host names the platform may send a W3C traceparent to on outbound HTTP calls (for example the
        /// Platform API and Credential Broker hosts). Empty (the default) sends traceparent to every host, which is what
        /// keeps run correlation working with no configuration; set it to stop trace ids reaching model providers and
        /// tenant tool or webhook hosts. Loopback hosts are always allowed. Tracestate and baggage are never sent.
        /// </summary>
        public string? TraceContextHosts { get; set; }

        /// <summary>Returns the type name only.</summary>
        /// <returns>The constant text "PropagationSettings".</returns>
        public override string ToString() => nameof(PropagationSettings);
    }

    /// <summary>The OTLP exporter settings. Headers come from a secret source (for example the environment variable Observability__Otlp__Headers) and are never committed.</summary>
    public sealed class OtlpSettings
    {
        /// <summary>The collector or backend endpoint. Empty means no exporter is registered.</summary>
        public string? Endpoint { get; set; }

        /// <summary>"grpc" or "http/protobuf".</summary>
        public string Protocol { get; set; } = "grpc";

        /// <summary>Request headers as "key=value,key2=value2" (for example an Arize api key); read from a secret source, never logged.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string? Headers { get; set; }

        /// <summary>Head-sampling ratio in [0,1] for traces; unset uses <see cref="ObservabilityOptions.SampleRate"/>. Error spans are kept regardless.</summary>
        public double? SamplingRatio { get; set; }

        /// <summary>
        /// Whether metrics are sent to the endpoint as well as traces (default true). Set false for a backend that only accepts traces,
        /// such as a local Arize Phoenix, so the metric exporter does not log a failure on every export.
        /// </summary>
        public bool ExportMetrics { get; set; } = true;

        /// <summary>The service.name resource attribute; unset lets the host choose.</summary>
        public string? ServiceName { get; set; }

        /// <summary>
        /// Allows a plain http endpoint on a non-loopback host (default false). Without it such an endpoint registers no
        /// exporter, because span data and headers would cross the network unencrypted. Even with it, Headers are never
        /// attached to a non-loopback http endpoint.
        /// </summary>
        public bool AllowInsecureEndpoint { get; set; }

        /// <summary>Returns the type name only; Headers hold a secret and are never rendered.</summary>
        /// <returns>The constant text "OtlpSettings".</returns>
        public override string ToString() => nameof(OtlpSettings);
    }
}
