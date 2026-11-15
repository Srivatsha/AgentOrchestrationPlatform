// File: TelemetryNames.cs
// The ONE place the platform's ActivitySource, Meter, activity (span) names and metric names are
// defined. Hosts, components and the OpenTelemetry adapter all refer to these constants; the adapter
// subscribes to the source and meter names, never to anything vendor specific.

namespace AgentPlatform.Observability.Application.Telemetry;

/// <summary>Constant source, activity and metric names.</summary>
public static class TelemetryNames
{
    /// <summary>The name of the platform ActivitySource used by orchestration, node and tool spans.</summary>
    public const string ActivitySourceName = "AgentPlatform";

    /// <summary>The name of the platform Meter (every platform instrument lives on this one meter).</summary>
    public const string MeterName = "AgentPlatform";

    /// <summary>Activity name: the run, as one span over the whole execution in the Runner.</summary>
    public const string RunActivity = "run";

    /// <summary>Activity name: one node execution.</summary>
    public const string NodeActivity = "node";

    /// <summary>Activity name: one tool call at the toolkit boundary.</summary>
    public const string ToolCallActivity = "tool.call";

    /// <summary>Activity name: the Platform API starting (dispatching) a run.</summary>
    public const string RunStartActivity = "run.start";

    /// <summary>Activity name: the Platform API's request span for a public (user-facing) route, a new trace root linked to the caller's supplied context.</summary>
    public const string PublicRequestActivity = "http.server.public";

    /// <summary>Activity name: one firing of a trigger by the scheduler (a root activity).</summary>
    public const string TriggerFireActivity = "trigger.fire";

    /// <summary>Activity name: one SLA escalation sweep (a root activity).</summary>
    public const string SlaEscalationActivity = "approval.sla_sweep";

    /// <summary>Metric: tokens used, tagged by direction, tenant, project, model and user.</summary>
    public const string MetricLlmTokens = "agentplatform.llm.tokens";

    /// <summary>Metric: cost in US dollars, tagged by tenant, project, model and user.</summary>
    public const string MetricLlmCost = "agentplatform.llm.cost";

    /// <summary>Metric: LLM call latency histogram in seconds.</summary>
    public const string MetricLlmDuration = "agentplatform.llm.duration";

    /// <summary>Metric: finished runs, tagged by outcome.</summary>
    public const string MetricRunCount = "agentplatform.run.count";

    /// <summary>Metric: run duration histogram in seconds, tagged by outcome.</summary>
    public const string MetricRunDuration = "agentplatform.run.duration";

    /// <summary>Metric: how long an approval waited before it was decided, in seconds, tagged by outcome.</summary>
    public const string MetricApprovalWait = "agentplatform.approval.wait";
}
