// File: PlatformTelemetry.cs
// The platform's vendor-neutral instrumentation surface, built ONLY on BCL System.Diagnostics types
// (ActivitySource, Meter and their instruments). Components (LLM Gateway adapter, Runner, Approvals,
// Platform API) record spans and metrics here; they never reference an OpenTelemetry package. The
// adapter project AgentPlatform.Observability.OpenTelemetry subscribes to this source and meter by
// name and exports whatever it sees, so replacing OpenTelemetry with another SDK (or a test fake
// listener) needs no component change.
//
// METRIC LABEL RULE: only bounded tags are ever attached (tenant, project, model, provider, user,
// outcome, direction, node type). Run ids, node ids and trigger ids are span attributes only; the
// helpers below take no parameter for them, so a caller cannot add one by accident.

using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>Holds the platform ActivitySource, Meter and instruments plus small recording helpers.</summary>
public static class PlatformTelemetry
{
    private const string Version = "1.0.0";

    /// <summary>The shared source for the platform's own (non-LLM-emitter) activities.</summary>
    public static readonly ActivitySource Source = new(TelemetryNames.ActivitySourceName, Version);

    /// <summary>The shared meter every platform instrument is created on.</summary>
    public static readonly Meter Meter = new(TelemetryNames.MeterName, Version);

    private static readonly Counter<long> LlmTokens = Meter.CreateCounter<long>(TelemetryNames.MetricLlmTokens, unit: "{token}", description: "LLM tokens used.");
    private static readonly Counter<double> LlmCost = Meter.CreateCounter<double>(TelemetryNames.MetricLlmCost, unit: "USD", description: "LLM spend in US dollars.");
    private static readonly Histogram<double> LlmDuration = Meter.CreateHistogram<double>(TelemetryNames.MetricLlmDuration, unit: "s", description: "LLM call latency.");
    private static readonly Counter<long> RunCount = Meter.CreateCounter<long>(TelemetryNames.MetricRunCount, unit: "{run}", description: "Finished runs by outcome.");
    private static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>(TelemetryNames.MetricRunDuration, unit: "s", description: "Run duration by outcome.");
    private static readonly Histogram<double> ApprovalWait = Meter.CreateHistogram<double>(TelemetryNames.MetricApprovalWait, unit: "s", description: "Time an approval waited before it was decided.");

    /// <summary>
    /// Records the metrics of one finished LLM call: tokens by direction, cost, and latency.
    /// </summary>
    /// <param name="tenantId">The tenant (bounded label).</param>
    /// <param name="projectId">The project, or "none" when the call was not project scoped.</param>
    /// <param name="userId">The user, or "none".</param>
    /// <param name="model">The model id.</param>
    /// <param name="provider">The provider id.</param>
    /// <param name="inputTokens">Prompt tokens.</param>
    /// <param name="outputTokens">Completion tokens.</param>
    /// <param name="costUsd">Cost in US dollars.</param>
    /// <param name="latency">The call latency.</param>
    /// <param name="isError">Whether the call failed.</param>
    /// <remarks>
    /// Steps:
    /// 1. Build the bounded tag set (tenant, project, user, model).
    /// 2. Add input and output tokens as two counter increments distinguished by the direction tag.
    /// 3. Add the cost, and record the latency with provider and outcome tags only (no tenant or user,
    ///    keeping the histogram small).
    /// </remarks>
    public static void RecordLlmCall(string tenantId, string projectId, string userId, string model, string provider, long inputTokens, long outputTokens, decimal costUsd, TimeSpan latency, bool isError)
    {
        var inTags = new TagList
        {
            { TelemetryAttributeNames.PlatformTenantId, tenantId },
            { TelemetryAttributeNames.PlatformProjectId, projectId },
            { TelemetryAttributeNames.PlatformUserId, userId },
            { TelemetryAttributeNames.MetricModel, model },
            { TelemetryAttributeNames.TokenDirection, "input" },
        };
        LlmTokens.Add(inputTokens, inTags);

        var outTags = new TagList
        {
            { TelemetryAttributeNames.PlatformTenantId, tenantId },
            { TelemetryAttributeNames.PlatformProjectId, projectId },
            { TelemetryAttributeNames.PlatformUserId, userId },
            { TelemetryAttributeNames.MetricModel, model },
            { TelemetryAttributeNames.TokenDirection, "output" },
        };
        LlmTokens.Add(outputTokens, outTags);

        var costTags = new TagList
        {
            { TelemetryAttributeNames.PlatformTenantId, tenantId },
            { TelemetryAttributeNames.PlatformProjectId, projectId },
            { TelemetryAttributeNames.PlatformUserId, userId },
            { TelemetryAttributeNames.MetricModel, model },
        };
        LlmCost.Add((double)costUsd, costTags);

        var latencyTags = new TagList
        {
            { TelemetryAttributeNames.MetricModel, model },
            { TelemetryAttributeNames.MetricProvider, provider },
            { TelemetryAttributeNames.PlatformOutcome, isError ? "error" : "ok" },
        };
        LlmDuration.Record(latency.TotalSeconds, latencyTags);
    }

    /// <summary>Records one finished run's count and duration, tagged by outcome only.</summary>
    /// <param name="outcome">Outcome name; mapped through the closed set in TelemetryLabelGuard (anything else becomes "other").</param>
    /// <param name="duration">How long the run took.</param>
    public static void RecordRun(string outcome, TimeSpan duration)
    {
        var tags = new TagList { { TelemetryAttributeNames.PlatformOutcome, TelemetryLabelGuard.Outcome(outcome) } };
        RunCount.Add(1, tags);
        RunDuration.Record(Math.Max(0, duration.TotalSeconds), tags);
    }

    /// <summary>Records how long an approval waited before a decision, tagged by outcome only.</summary>
    /// <param name="outcome">Bounded outcome name (for example approved, rejected, escalated).</param>
    /// <param name="wait">The wait from creation to decision.</param>
    public static void RecordApprovalWait(string outcome, TimeSpan wait)
    {
        var tags = new TagList { { TelemetryAttributeNames.PlatformOutcome, TelemetryLabelGuard.Outcome(outcome) } };
        ApprovalWait.Record(Math.Max(0, wait.TotalSeconds), tags);
    }
}
