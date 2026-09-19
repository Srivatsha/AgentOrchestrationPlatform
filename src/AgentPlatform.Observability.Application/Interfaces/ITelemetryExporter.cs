// File: ITelemetryExporter.cs
// The OCP seam for export destinations, per component-technical-specification.md §13:
// "new export destinations (App Insights, Grafana/Tempo, Arize) implement
// ITelemetryExporter and are registered at startup; instrumentation call sites never
// change." This chunk ships real, locally-runnable implementations (file-based, in
// Infrastructure/ExternalServices) rather than a SaaS vendor SDK, since no real
// external OTel backend is reachable in this environment - see this chunk's own
// SKILL.md "Do not" list: don't hardcode Arize (or any vendor) as the only exporter.

using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>
/// A single export destination for a normalized telemetry span. Multiple
/// implementations can be registered simultaneously (dual-write), and a tenant
/// requiring data residency can be routed to a different registered instance -
/// call sites (ITraceEnricher/ILlmSpanEmitter) never change either way.
/// </summary>
public interface ITelemetryExporter
{
    /// <summary>
    /// Sends one span to this exporter's destination.
    /// </summary>
    /// <param name="span">The normalized span to export.</param>
    /// <param name="cancellationToken">Cancellation for the export operation itself.</param>
    /// <returns>A task that completes once the export attempt finishes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Serialize <paramref name="span"/> into this destination's wire/file format.
    /// 2. Write it to the destination.
    /// Callers (ActivityTraceEnricher, OpenInferenceLlmSpanEmitter) invoke this
    /// fire-and-forget and swallow any exception it throws - an implementation is
    /// free to throw on failure rather than swallowing errors itself.
    /// </remarks>
    Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default);
}
