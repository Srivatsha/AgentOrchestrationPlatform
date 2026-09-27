// File: SemaphoreSessionCapacityGovernorTests.cs
// Proves the real semaphore governor component-technical-specification.md §6 requires actually
// bounds concurrency per target type, throws SessionCapacityExceededException immediately
// (never blocks) when exhausted, releases correctly on Dispose, and never double-releases a
// permit if a caller (incorrectly) disposes the same token twice.

namespace AgentPlatform.AgentRuntime.Tests.Unit;

using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using Xunit;

/// <summary>Unit tests for <see cref="SemaphoreSessionCapacityGovernor"/>'s real, per-target-type concurrency limiting.</summary>
public class SemaphoreSessionCapacityGovernorTests
{
    /// <summary>Builds a governor with a single target type configured to the given concurrency ceiling.</summary>
    /// <param name="maxForTarget">The concurrency ceiling to configure for <paramref name="targetType"/>.</param>
    /// <param name="targetType">The target type to configure the ceiling for.</param>
    /// <returns>A new governor over that one configured target type.</returns>
    private static SemaphoreSessionCapacityGovernor CreateGovernor(int maxForTarget, string targetType)
    {
        var options = new SessionCapacityOptions
        {
            MaxConcurrentSessionsByTargetType = { [targetType] = maxForTarget },
        };
        return new SemaphoreSessionCapacityGovernor(options);
    }

    /// <summary>Acquiring up to (but not beyond) the configured ceiling must succeed for every call.</summary>
    [Fact]
    public void Acquire_WithinCapacity_Succeeds()
    {
        var governor = CreateGovernor(maxForTarget: 2, "server-tcp");

        using var first = governor.Acquire("server-tcp");
        using var second = governor.Acquire("server-tcp");

        Assert.NotNull(first);
        Assert.NotNull(second);
    }

    /// <summary>Acquiring beyond the ceiling must throw immediately (sub-500ms), never block waiting for a slot to free up.</summary>
    [Fact]
    public void Acquire_BeyondCapacity_ThrowsImmediately_NeverBlocks()
    {
        var governor = CreateGovernor(maxForTarget: 1, "server-tcp");
        using var held = governor.Acquire("server-tcp");

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.Throws<SessionCapacityExceededException>(() => governor.Acquire("server-tcp"));
        stopwatch.Stop();

        Assert.Equal("server-tcp", ex.TargetType);
        Assert.Equal(1, ex.MaxConcurrentSessions);
        Assert.True(stopwatch.ElapsedMilliseconds < 500, "Acquire must fail fast, not block waiting for capacity.");
    }

    /// <summary>Releasing a held slot must make capacity available again for a subsequent Acquire.</summary>
    [Fact]
    public void Acquire_AfterRelease_SucceedsAgain()
    {
        var governor = CreateGovernor(maxForTarget: 1, "server-tcp");
        var first = governor.Acquire("server-tcp");
        Assert.Throws<SessionCapacityExceededException>(() => governor.Acquire("server-tcp"));

        first.Dispose();

        using var second = governor.Acquire("server-tcp");
        Assert.NotNull(second);
    }

    /// <summary>Two different target types must have fully independent capacity - exhausting one must never block the other.</summary>
    [Fact]
    public void Acquire_DifferentTargetTypes_AreIndependentGovernors()
    {
        var options = new SessionCapacityOptions
        {
            MaxConcurrentSessionsByTargetType = { ["server-tcp"] = 1, ["mainframe-tn3270"] = 1 },
        };
        var governor = new SemaphoreSessionCapacityGovernor(options);

        using var tcpSlot = governor.Acquire("server-tcp");
        using var mainframeSlot = governor.Acquire("mainframe-tn3270"); // must not be blocked by the tcp slot

        Assert.NotNull(tcpSlot);
        Assert.NotNull(mainframeSlot);
    }

    /// <summary>Disposing the same release token twice must never grant a phantom extra permit beyond the configured ceiling.</summary>
    [Fact]
    public void Release_CalledTwice_NeverOverReleasesTheSemaphore()
    {
        var governor = CreateGovernor(maxForTarget: 1, "server-tcp");
        var token = governor.Acquire("server-tcp");

        token.Dispose();
        token.Dispose(); // double-dispose must not grant a phantom extra permit

        using var second = governor.Acquire("server-tcp");
        Assert.Throws<SessionCapacityExceededException>(() => governor.Acquire("server-tcp"));
    }

    /// <summary>A target type with no explicit entry must fall back to the configured default ceiling, not unlimited concurrency.</summary>
    [Fact]
    public void UnconfiguredTargetType_FallsBackToDefaultCeiling()
    {
        var options = new SessionCapacityOptions { DefaultMaxConcurrentSessions = 1 };
        var governor = new SemaphoreSessionCapacityGovernor(options);

        using var first = governor.Acquire("unlisted-target");
        Assert.Throws<SessionCapacityExceededException>(() => governor.Acquire("unlisted-target"));
    }
}
