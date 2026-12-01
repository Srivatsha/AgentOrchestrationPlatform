// File: OrchestrationConcurrencyOptions.cs
// Configuration for how many Durable Task work items the Agent Runner processes at once
// (section "AgentRunner:Orchestration"). Durable Task's own defaults follow the CPU count, which is
// wrong for agent steps that spend nearly all their time waiting on a model or a tool; this type lets an
// operator size them, with defaults chosen for I/O-bound work and a validated range so a typo cannot
// start a Runner that opens thousands of concurrent work items.
//
// DEFAULTS (computed from Environment.ProcessorCount when a setting is absent):
//   MaxConcurrentActivities     = min(8 x CPU count, 256)   (an activity is one node execution: model, tool or HTTP call)
//   MaxConcurrentOrchestrations = min(4 x CPU count, 256)   (an orchestration work item is a replay plus its scheduling decisions; CPU-bound, so smaller)
// ALLOWED RANGE (an explicit value outside it refuses to start): 1 to 1024 for orchestrations, 1 to 1024 for activities.
// Both defaults are always inside the range because they are capped at 256 and floored at 1.
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Binds <c>AgentRunner:Orchestration</c>: the Runner's Durable Task concurrency limits. Leave a value unset to use the CPU-based default.</summary>
public sealed class OrchestrationConcurrencyOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "AgentRunner:Orchestration";

    /// <summary>Smallest allowed value for either setting.</summary>
    public const int MinAllowed = 1;

    /// <summary>Largest allowed value for either setting.</summary>
    public const int MaxAllowed = 1024;

    /// <summary>Cap applied to the CPU-based defaults (an explicit setting may go up to <see cref="MaxAllowed"/>).</summary>
    public const int DefaultCap = 256;

    /// <summary>Default orchestration work items per CPU.</summary>
    public const int OrchestrationsPerCpu = 4;

    /// <summary>Default activity work items per CPU.</summary>
    public const int ActivitiesPerCpu = 8;

    /// <summary>Most orchestration work items processed at once, or null for the default (4 x CPU count, capped at 256).</summary>
    public int? MaxConcurrentOrchestrations { get; set; }

    /// <summary>Most activity work items processed at once, or null for the default (8 x CPU count, capped at 256).</summary>
    public int? MaxConcurrentActivities { get; set; }

    /// <summary>Binds the section from configuration, turning a non-numeric value into the same plain refusal as an out-of-range one.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The bound (not yet validated) options. An empty string behaves as unset (the default).</returns>
    /// <exception cref="InvalidOperationException">When a value is not a whole number.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind the section; ConfigurationBinder throws its own message for text it cannot read as a number.
    /// 2. Catch that failure and rethrow a plain message naming the section and the allowed range (the binder's message is not shown; its inner exception is kept for diagnosis).
    /// </remarks>
    public static OrchestrationConcurrencyOptions Bind(IConfiguration configuration)
    {
        var options = new OrchestrationConcurrencyOptions();
        try
        {
            configuration.GetSection(SectionName).Bind(options);
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidOperationException(
                $"{SectionName}:MaxConcurrentOrchestrations and {SectionName}:MaxConcurrentActivities must each be a whole number from {MinAllowed} to {MaxAllowed}, or removed to use the default. One of them is not a number.", ex);
        }

        return options;
    }

    /// <summary>Computes the effective values and refuses out-of-range explicit settings.</summary>
    /// <param name="cpuCount">The machine's CPU count (injected so tests do not depend on the host).</param>
    /// <returns>The validated effective limits.</returns>
    /// <exception cref="InvalidOperationException">When an explicit value is outside 1 to 1024.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Take the explicit value, or the CPU-based default when unset.
    /// 2. Cap a default at 256 and floor it at 1 (an explicit value is never silently changed).
    /// 3. Refuse an explicit value outside 1 to 1024 with a plain message naming the setting and the range.
    /// </remarks>
    public EffectiveOrchestrationConcurrency Resolve(int cpuCount)
    {
        var cpus = Math.Max(1, cpuCount);
        var orchestrations = MaxConcurrentOrchestrations ?? Math.Clamp(cpus * OrchestrationsPerCpu, MinAllowed, DefaultCap);
        var activities = MaxConcurrentActivities ?? Math.Clamp(cpus * ActivitiesPerCpu, MinAllowed, DefaultCap);
        Require(orchestrations, "MaxConcurrentOrchestrations");
        Require(activities, "MaxConcurrentActivities");
        return new EffectiveOrchestrationConcurrency(orchestrations, activities, MaxConcurrentOrchestrations is null, MaxConcurrentActivities is null);
    }

    /// <summary>Refuses a value outside the allowed range.</summary>
    /// <param name="value">The value to check.</param>
    /// <param name="name">The setting name for the message.</param>
    private static void Require(int value, string name)
    {
        if (value < MinAllowed || value > MaxAllowed)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{name} is {value}, which is not allowed. Use a whole number from {MinAllowed} to {MaxAllowed}, or remove the setting to use the default.");
        }
    }
}

/// <summary>The validated concurrency limits the Runner applies, and whether each came from the default.</summary>
/// <param name="MaxConcurrentOrchestrations">Orchestration work items processed at once.</param>
/// <param name="MaxConcurrentActivities">Activity work items processed at once.</param>
/// <param name="OrchestrationsDefaulted">True when no explicit orchestration value was configured.</param>
/// <param name="ActivitiesDefaulted">True when no explicit activity value was configured.</param>
public sealed record EffectiveOrchestrationConcurrency(int MaxConcurrentOrchestrations, int MaxConcurrentActivities, bool OrchestrationsDefaulted, bool ActivitiesDefaulted);
