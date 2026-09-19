// File: NullTelemetryExporter.cs
// A second, trivial ITelemetryExporter implementation whose only job is proving the
// OCP seam is real: swapping export destinations is a registration/config choice, not
// a code change to ITraceEnricher/ILlmSpanEmitter. Also has a genuine use per this
// chunk's Security checklist ("exporter destinations are configurable per
// tenant/environment, so a tenant requiring data residency can be routed to a
// self-hosted Phoenix instance instead") - until that tenant's real destination is
// wired up, routing it here is a safe, explicit "export nothing" rather than a silent
// default to whatever exporter happens to be registered first.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// An <see cref="ITelemetryExporter"/> that discards every span it's given.
/// </summary>
public sealed class NullTelemetryExporter : ITelemetryExporter
{
    /// <summary>
    /// One sentence: discards <paramref name="span"/> and returns immediately.
    /// </summary>
    /// <param name="span">The span that will not be exported.</param>
    /// <param name="cancellationToken">Unused - present only to satisfy the interface.</param>
    /// <returns>An already-completed task.</returns>
    public Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
