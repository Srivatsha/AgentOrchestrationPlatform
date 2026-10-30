// File: ManualTimeProvider.cs
// A minimal, hand-rolled TimeProvider whose clock only advances when a test explicitly tells it
// to - used so the stale-claim sweep's threshold tests are deterministic and never race real wall
// clock time. Matches build-credential-broker's own ManualTimeProvider.cs precedent exactly
// (Microsoft.Extensions.TimeProvider.Testing's FakeTimeProvider was deliberately not pulled in as
// a new package dependency just for this - TimeProvider.GetUtcNow() is the only member this suite
// needs to control).

namespace AgentPlatform.QueuesService.Tests.Fakes;

/// <summary>A <see cref="TimeProvider"/> whose current time is set explicitly by the test.</summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    /// <summary>Creates the provider starting at the given instant.</summary>
    /// <param name="start">The initial "current time."</param>
    public ManualTimeProvider(DateTimeOffset start)
    {
        _now = start;
    }

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Moves the clock forward by <paramref name="delta"/>.</summary>
    /// <param name="delta">How far forward to advance.</param>
    public void Advance(TimeSpan delta) => _now += delta;
}
