// File: LeaseTimingOptions.cs
// Timing knobs shared by every lease-guarded background job (configuration section BackgroundServices:Lease). Defaults
// favour fast takeover without hammering the database: a non-holder re-attempts every 10 seconds, a holder proves
// ownership every 5 seconds. Tests set both to a fraction of a second.

namespace AgentPlatform.Coordination.Application;

/// <summary>Retry and verification intervals of a lease-guarded job.</summary>
public sealed class LeaseTimingOptions
{
    /// <summary>The configuration section these bind from.</summary>
    public const string SectionName = "BackgroundServices:Lease";

    /// <summary>Gets or sets how often an instance that does not hold the lease tries to take it.</summary>
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Gets or sets how often the holder proves it still owns the lease.</summary>
    public TimeSpan VerifyInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets how long a new holder waits after acquiring the lease before it starts the guarded work (null means
    /// one and a half verification intervals). This is what closes the hand-over gap: SQL Server drops a dead holder's lock the
    /// instant its session ends, but the old holder can only notice at its next ownership check (up to one VerifyInterval
    /// later). Waiting longer than that before starting means a former holder that is still alive has stopped its work first.
    /// While waiting, the new holder keeps verifying its own ownership.
    /// </summary>
    public TimeSpan? TakeoverGrace { get; set; }

    /// <summary>Gets the effective takeover grace (the configured value, or one and a half verification intervals).</summary>
    public TimeSpan EffectiveTakeoverGrace => TakeoverGrace ?? TimeSpan.FromTicks(VerifyInterval.Ticks * 3 / 2);
}
