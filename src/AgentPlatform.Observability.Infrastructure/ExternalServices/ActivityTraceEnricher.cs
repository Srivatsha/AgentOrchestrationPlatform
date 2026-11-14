// File: ActivityTraceEnricher.cs
// Concrete ITraceEnricher, implemented on top of System.Diagnostics.Activity - the BCL
// type that natively models the OTel data model (TraceId/SpanId/Baggage/Tags) and is
// what any real OpenTelemetry .NET SDK listens to. This class is also where the
// "parallel concern, not a replacement" instruction from this chunk's brief is made
// real: it pushes the same RunId/TenantId/WorkflowVersionId into the ambient
// Activity's baggage (for trace/span correlation) AND into the current ILogger scope
// (for NLog log-line correlation, via Microsoft.Extensions.Logging's provider-agnostic
// ILogger.BeginScope - NLog.Extensions.Logging maps a dictionary-shaped scope into its
// own ScopeContext automatically, which a consuming host's nlog.config can render with
// ${scopeproperty:item=RunId}). Neither surface knows about the other; they just happen
// to receive the same values from the same call.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Models;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Domain.ValueObjects;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Observability.Infrastructure.ExternalServices;

/// <summary>
/// <see cref="ITraceEnricher"/> implementation backed by <see cref="Activity"/> baggage
/// (for trace propagation) and <see cref="ILogger"/> scopes (for log-line correlation).
/// </summary>
public sealed class ActivityTraceEnricher : ITraceEnricher
{
    private readonly IEnumerable<ITelemetryExporter> _generalTraceExporters;
    private readonly ILogger<ActivityTraceEnricher> _logger;

    /// <summary>
    /// Creates the enricher.
    /// </summary>
    /// <param name="generalTraceExporters">
    /// The exporters registered for general (non-LLM) trace spans - keyed as "general"
    /// so the same ITelemetryExporter interface can also serve LLM spans under a
    /// different key without the two groups colliding in the container.
    /// </param>
    /// <param name="logger">Used both for correlation (via BeginScope) and to report exporter failures.</param>
    public ActivityTraceEnricher(
        [FromKeyedServices("general")] IEnumerable<ITelemetryExporter> generalTraceExporters,
        ILogger<ActivityTraceEnricher> logger)
    {
        _generalTraceExporters = generalTraceExporters;
        _logger = logger;
    }

    /// <summary>
    /// Attaches the run's correlation identifiers to the ambient trace and log scope,
    /// and emits a "run.start" general trace span carrying the same identifiers.
    /// </summary>
    /// <param name="runId">The run this trace belongs to.</param>
    /// <param name="tenantId">The tenant that owns this run.</param>
    /// <param name="versionId">The promoted workflow version being executed.</param>
    /// <remarks>
    /// Steps:
    /// 1. Use the ambient Activity if one already exists (e.g. started by ASP.NET
    ///    Core's own instrumentation for the inbound request); otherwise start a
    ///    new root Activity from this library's own ActivitySource, so baggage has
    ///    somewhere to live even when no host instrumentation is present (as in a
    ///    plain console harness or this library's own tests).
    /// 2. Set RunId/TenantId/WorkflowVersionId as both Activity Baggage (propagates
    ///    to every child span, including across a process boundary via W3C baggage
    ///    propagation headers) and Activity Tags (visible on this span itself).
    /// 3. Push the same three values into the current ILogger scope via BeginScope,
    ///    so every log line emitted for the rest of this logical call chain carries
    ///    them as structured properties - this is the log-line side of the
    ///    correlation guarantee, independent of the trace pipeline above. The
    ///    returned IDisposable is deliberately not disposed: its lifetime is meant
    ///    to match the run, and this interface has no "end of run" hook to dispose
    ///    it from - the same one-shot, never-detached semantics Activity Baggage has.
    /// 4. Build a normalized "run.start" TelemetrySpanRecord and fan it out,
    ///    fire-and-forget, to every registered general-trace exporter.
    /// </remarks>
    public void EnrichCurrentTrace(RunId runId, TenantId tenantId, WorkflowVersionId versionId)
    {
        var activity = Activity.Current ?? ObservabilityActivitySource.Source.StartActivity(TelemetryNames.RunStartActivity, ActivityKind.Server);

        var runIdText = runId.ToString();
        var tenantIdText = tenantId.ToString();
        var versionIdText = versionId.ToString();

        if (activity is not null)
        {
            activity.SetBaggage(TelemetryAttributeNames.PlatformRunId, runIdText);
            activity.SetBaggage(TelemetryAttributeNames.PlatformTenantId, tenantIdText);
            activity.SetBaggage(TelemetryAttributeNames.PlatformWorkflowVersionId, versionIdText);
            activity.SetTag(TelemetryAttributeNames.PlatformRunId, runIdText);
            activity.SetTag(TelemetryAttributeNames.PlatformTenantId, tenantIdText);
            activity.SetTag(TelemetryAttributeNames.PlatformWorkflowVersionId, versionIdText);
        }
        else
        {
            _logger.LogWarning(
                "EnrichCurrentTrace could not obtain or start an Activity for run {RunId}; trace baggage was not attached, only log-scope correlation will be available.",
                runIdText);
        }

        // Log-line correlation: intentionally not disposed (see remarks above).
        _logger.BeginScope(new Dictionary<string, object>
        {
            ["RunId"] = runIdText,
            ["TenantId"] = tenantIdText,
            ["WorkflowVersionId"] = versionIdText,
        });

        var record = new TelemetrySpanRecord(
            TraceId: activity?.TraceId.ToString() ?? runIdText,
            SpanId: activity?.SpanId.ToString() ?? Guid.NewGuid().ToString("N"),
            SpanName: TelemetryNames.RunStartActivity,
            SpanKind: "general",
            StartTimeUtc: DateTimeOffset.UtcNow,
            Duration: TimeSpan.Zero,
            IsError: false,
            Attributes: new Dictionary<string, string>
            {
                [TelemetryAttributeNames.PlatformRunId] = runIdText,
                [TelemetryAttributeNames.PlatformTenantId] = tenantIdText,
                [TelemetryAttributeNames.PlatformWorkflowVersionId] = versionIdText,
            });

        FireAndForgetDispatcher.Dispatch(_generalTraceExporters, record, _logger);
    }
}
