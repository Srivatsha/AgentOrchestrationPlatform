// File: LoadedMachine.cs
// One place that sizes the "give up and fail" waits of the Runner's integration tests for a machine that is busy. These waits (worker ready, run
// parked, run finished, approval row appeared) say "stop waiting and report", they are never the thing a test asserts. Before build-test-stability
// they were 30 to 90 seconds, which held on an idle machine and failed in full-suite runs, where up to a dozen test classes plus other branches' agents
// shared one SQL Server and a worker needed longer to start or an instance longer to be picked up. A wait that really hangs still fails, only later.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>Raises a test wait bound to a floor that holds on a loaded machine.</summary>
public static class LoadedMachine
{
    /// <summary>The smallest bound any "wait for the platform" step may have: four minutes.</summary>
    public static readonly TimeSpan Floor = TimeSpan.FromMinutes(4);

    /// <summary>Returns the requested bound, raised to <see cref="Floor"/> when it is shorter.</summary>
    /// <param name="requested">The bound the test asked for.</param>
    /// <returns>The larger of the two.</returns>
    public static TimeSpan Bound(TimeSpan requested) => requested < Floor ? Floor : requested;
}
