// File: ISamplingPolicy.cs
// Backs component-technical-specification.md §13's Design & build checklist item:
// "Sampling policy defined for high-volume traces (e.g. tail-based sampling that
// always keeps error traces, regardless of sample rate)." Kept as its own interface
// (rather than inlined into the exporter dispatch logic) so the policy is independently
// testable and swappable without touching ActivityTraceEnricher/OpenInferenceLlmSpanEmitter.

using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>
/// Decides whether a given span should actually be forwarded to exporters, given the
/// deployment's configured sample rate.
/// </summary>
public interface ISamplingPolicy
{
    /// <summary>
    /// One sentence: decides whether <paramref name="span"/> should be exported.
    /// </summary>
    /// <param name="span">The candidate span.</param>
    /// <param name="configuredSampleRate">
    /// The deployment's configured sample rate in [0.0, 1.0]; 1.0 means "export everything."
    /// </param>
    /// <returns>True if the span should be forwarded to exporters.</returns>
    bool ShouldExport(TelemetrySpanRecord span, double configuredSampleRate);
}
