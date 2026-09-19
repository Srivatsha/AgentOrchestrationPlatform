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
}
