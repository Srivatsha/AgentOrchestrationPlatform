// File: FireAndForgetDispatcher.cs
// Shared exception-isolation logic for handing a span to a set of exporters, used by
// both ActivityTraceEnricher and OpenInferenceLlmSpanEmitter. Pulled into its own file
// rather than duplicated in each, since component-technical-specification.md §13 states
// the same requirement in both interfaces' remarks: "a failure in one exporter must not
// block or delay the caller's response" - one implementation means that guarantee can't
// drift between the two call sites.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// Dispatches a span to every exporter in a set without ever letting an exporter's
/// exception - synchronous or asynchronous - propagate back to the caller.
/// </summary>
internal static class FireAndForgetDispatcher
{
    /// <summary>
    /// Starts one export attempt per exporter and returns immediately; none of them
    /// are awaited by the caller.
    /// </summary>
    /// <param name="exporters">The exporters to fan out to.</param>
    /// <param name="span">The span being exported.</param>
    /// <param name="logger">Where a failed exporter's exception gets logged - never rethrown.</param>
    /// <remarks>
    /// Steps:
    /// 1. For each exporter, schedule an independent fire-and-forget task via
    ///    Task.Run - one slow or throwing exporter never blocks another.
    /// 2. Each task's body wraps the exporter call in try/catch. The call
    ///    expression itself sits inside the try, so this catches both a
    ///    synchronous throw (before any Task is even returned) and an
    ///    asynchronous fault (surfaced by the awaited Task) the same way.
    /// 3. On failure, log a warning naming the exporter and span, then drop
    ///    the telemetry - never rethrow, per the interfaces' fire-and-forget contract.
    /// </remarks>
    public static void Dispatch(IEnumerable<ITelemetryExporter> exporters, TelemetrySpanRecord span, ILogger logger)
    {
        foreach (var exporter in exporters)
        {
            _ = DispatchOneAsync(exporter, span, logger);
        }
    }

    /// <summary>
    /// One sentence: exports <paramref name="span"/> to <paramref name="exporter"/>, swallowing any failure.
    /// </summary>
    /// <param name="exporter">The single exporter to invoke.</param>
    /// <param name="span">The span being exported.</param>
    /// <param name="logger">Where a failure gets logged.</param>
    /// <returns>A task that always completes successfully, regardless of the exporter's outcome.</returns>
    private static async Task DispatchOneAsync(ITelemetryExporter exporter, TelemetrySpanRecord span, ILogger logger)
    {
        try
        {
            await exporter.ExportAsync(span).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Telemetry exporter {ExporterType} failed while exporting span {SpanName} ({SpanId}); the span was dropped, but the caller's execution was not affected.",
                exporter.GetType().Name,
                span.SpanName,
                span.SpanId);
        }
    }
}
