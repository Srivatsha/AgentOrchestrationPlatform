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
}
