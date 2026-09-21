// File: CronConfig.cs
// The JSON shape of a Cron trigger's registry.Triggers.ConfigJson - {"cronExpression": "*/5 * * * *"}.
// Kept as its own tiny type (not inlined into CronTrigger.cs) so the config shape is easy to spot
// and reuse from a future trigger-authoring surface (Studio) without duplicating the property name.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

/// <summary>The JSON configuration shape for a <c>"Cron"</c>-type trigger.</summary>
public sealed class CronConfig
{
    /// <summary>A standard 5-field cron expression (minute hour day-of-month month day-of-week), UTC.</summary>
    public string CronExpression { get; set; } = string.Empty;
}
