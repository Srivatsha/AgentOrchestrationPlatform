// File: QueueConsumerOptions.cs
// The tunable limits of the queue consumer (configuration section BackgroundServices:QueueConsumer). Every default is the safe one; the bounds exist so one huge queue or one
// stuck run can never hold the worker lease loop (threat note QC11).

namespace AgentPlatform.QueueConsumer.Application;

/// <summary>Limits and intervals of the queue worker.</summary>
public sealed class QueueConsumerOptions
{
    /// <summary>How often a cycle runs while this instance holds the lease. Default 10 seconds.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>How old a claim must be before the sweep may recover an item that has no run. Default 10 minutes.</summary>
    public TimeSpan StaleClaimThreshold { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long a run may stay non-terminal before the engine is asked about it. Default 10 minutes.</summary>
    public TimeSpan RunCheckAfter { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How often a long-active run is asked about again (a run paused on an approval for hours is looked at once per interval). Default 5 minutes.</summary>
    public TimeSpan RunRecheckInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The most runs started for one trigger in one cycle. Default 50.</summary>
    public int MaxStartsPerTriggerPerCycle { get; set; } = 50;

    /// <summary>The most finished runs written back to items in one cycle. Default 200.</summary>
    public int MaxOutcomesPerCycle { get; set; } = 200;

    /// <summary>The most runs the engine is asked about in one cycle. Default 25.</summary>
    public int MaxEngineChecksPerCycle { get; set; } = 25;

    /// <summary>The largest item payload (UTF-8 bytes) passed to a run. Default 256 KB.</summary>
    public int MaxPayloadBytes { get; set; } = 256 * 1024;

    /// <summary>The largest <see cref="MaxPayloadBytes"/> that may be configured: 1 MiB, the most a run input may carry from a queue item.</summary>
    public const int MaxPayloadBytesCeiling = 1024 * 1024;

    /// <summary>The shortest <see cref="StaleClaimThreshold"/> that may be configured: below this a slow claim-to-link gap could reclaim an item whose run was just starting.</summary>
    public static readonly TimeSpan MinimumStaleClaimThreshold = TimeSpan.FromMinutes(2);

    /// <summary>Lists what is wrong with these options.</summary>
    /// <returns>One message per problem; empty when the options are valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Require MaxPayloadBytes above zero and not above the ceiling.
    /// 2. Require StaleClaimThreshold of at least two minutes, and the poll, check and recheck intervals above zero.
    /// 3. Require each per-cycle maximum above zero (a zero would silently stop starts, outcomes or engine checks).
    /// </remarks>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (MaxPayloadBytes <= 0 || MaxPayloadBytes > MaxPayloadBytesCeiling)
        {
            problems.Add($"MaxPayloadBytes must be between 1 and {MaxPayloadBytesCeiling}.");
        }

        if (StaleClaimThreshold < MinimumStaleClaimThreshold)
        {
            problems.Add($"StaleClaimThreshold must be at least {MinimumStaleClaimThreshold.TotalMinutes:0} minutes.");
        }

        if (PollInterval <= TimeSpan.Zero || RunCheckAfter <= TimeSpan.Zero || RunRecheckInterval <= TimeSpan.Zero)
        {
            problems.Add("PollInterval, RunCheckAfter and RunRecheckInterval must be above zero.");
        }

        if (MaxStartsPerTriggerPerCycle <= 0 || MaxOutcomesPerCycle <= 0 || MaxEngineChecksPerCycle <= 0)
        {
            problems.Add("MaxStartsPerTriggerPerCycle, MaxOutcomesPerCycle and MaxEngineChecksPerCycle must be above zero.");
        }

        return problems;
    }
}
