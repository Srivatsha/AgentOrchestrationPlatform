// File: ManualTimeProvider.cs
// A hand-advanced TimeProvider double - the seam this chunk's own Definition of Done item ("SLA
// monitor tested with a fake clock, not real elapsed time") depends on. Mirrors
// build-credential-broker's identically-purposed ManualTimeProvider.cs precedent: no real
// Task.Delay/Thread.Sleep anywhere, "elapsed time" is purely whatever a test calls Advance with.

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

/// <summary>A <see cref="TimeProvider"/> whose "now" only moves when a test calls <see cref="Advance"/>.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    /// <summary>Creates the fake clock, starting at the given instant.</summary>
    /// <param name="start">The initial "now".</param>
    public ManualTimeProvider(DateTimeOffset start)
    {
        _now = start;
    }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves this clock's "now" forward by the given amount - the only way time passes for this provider.</summary>
    /// <param name="amount">How far forward to move.</param>
    public void Advance(TimeSpan amount) => _now += amount;
}
