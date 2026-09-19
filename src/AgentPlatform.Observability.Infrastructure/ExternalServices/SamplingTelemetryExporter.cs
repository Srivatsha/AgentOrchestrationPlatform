// File: SamplingTelemetryExporter.cs
// Decorator that applies ISamplingPolicy in front of any other ITelemetryExporter,
// so sampling is itself an OCP-friendly, swappable concern rather than logic baked
// into every exporter implementation or every call site.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// Wraps an inner <see cref="ITelemetryExporter"/>, forwarding a span to it only when
/// <see cref="ISamplingPolicy"/> says the span should be exported at the configured rate.
/// </summary>
public sealed class SamplingTelemetryExporter : ITelemetryExporter
{
    private readonly ITelemetryExporter _inner;
    private readonly ISamplingPolicy _samplingPolicy;
    private readonly double _sampleRate;

    /// <summary>
    /// Creates the decorator around a concrete destination exporter.
    /// </summary>
    /// <param name="inner">The exporter to forward sampled-in spans to.</param>
    /// <param name="samplingPolicy">The policy deciding which spans pass through.</param>
    /// <param name="sampleRate">The configured sample rate in [0.0, 1.0].</param>
    public SamplingTelemetryExporter(ITelemetryExporter inner, ISamplingPolicy samplingPolicy, double sampleRate)
    {
        _inner = inner;
        _samplingPolicy = samplingPolicy;
        _sampleRate = sampleRate;
    }

    /// <summary>
    /// One sentence: forwards <paramref name="span"/> to the inner exporter only if sampled in.
    /// </summary>
    /// <param name="span">The candidate span.</param>
    /// <param name="cancellationToken">Cancellation for the inner export call.</param>
    /// <returns>A task that completes once the (possibly skipped) export finishes.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the sampling policy whether this span should be exported - error
    ///    spans always say yes, per AlwaysKeepErrorsSamplingPolicy.
    /// 2. If not, return a completed task without touching the inner exporter at all.
    /// 3. If so, delegate to the inner exporter as-is - this decorator adds no
    ///    other behavior, so a failure in the inner exporter still surfaces to
    ///    FireAndForgetDispatcher exactly as if this decorator weren't there.
    /// </remarks>
    public Task ExportAsync(TelemetrySpanRecord span, CancellationToken cancellationToken = default)
    {
        return _samplingPolicy.ShouldExport(span, _sampleRate)
            ? _inner.ExportAsync(span, cancellationToken)
            : Task.CompletedTask;
    }
}
