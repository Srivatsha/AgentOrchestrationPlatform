// File: CallerContextAccessorTests.cs
// Real-implementation unit tests for CallerContextAccessor (post-completion review #1, R2) - until
// now every test used FixedCallerContextAccessor, so this real, host-populated implementation never
// ran, and ResetForTesting() was a public, documented test-only method that nothing called. These
// tests exercise the real class directly (no EF Core/database needed - it is a pure in-memory
// AsyncLocal<Guid?> wrapper), and each resets the static ambient slot in its constructor so every
// test starts from a genuinely clean slate regardless of how xunit schedules test execution.

namespace AgentPlatform.ProjectsService.Tests.Infrastructure;

using AgentPlatform.ProjectsService.Infrastructure.Context;

using Xunit;

/// <summary>Unit tests for the real <see cref="CallerContextAccessor"/> implementation. See this file's header for why <see cref="FixedCallerContextAccessor"/> alone was not enough.</summary>
public sealed class CallerContextAccessorTests
{
    /// <summary>Resets the static ambient caller slot before every test, so no test observes another test's leftover state.</summary>
    public CallerContextAccessorTests()
    {
        CallerContextAccessor.ResetForTesting();
    }

    /// <summary>Reading CurrentUserId before any SetCurrent call throws InvalidOperationException - there is no caller to resolve yet.</summary>
    [Fact]
    public void CurrentUserId_BeforeSetCurrent_ThrowsInvalidOperationException()
    {
        var sut = new CallerContextAccessor();

        Assert.Throws<InvalidOperationException>(() => _ = sut.CurrentUserId);
    }

    /// <summary>SetCurrent(Guid.Empty) throws ArgumentException - a caller identity can never be the empty guid.</summary>
    [Fact]
    public void SetCurrent_GuidEmpty_ThrowsArgumentException()
    {
        var sut = new CallerContextAccessor();

        Assert.Throws<ArgumentException>(() => sut.SetCurrent(Guid.Empty));
    }

    /// <summary>A valid SetCurrent populates CurrentUserId with the exact value supplied.</summary>
    [Fact]
    public void SetCurrent_ValidUserId_PopulatesCurrentUserId()
    {
        var sut = new CallerContextAccessor();
        var userId = Guid.NewGuid();

        sut.SetCurrent(userId);

        Assert.Equal(userId, sut.CurrentUserId);
    }

    /// <summary>A second SetCurrent within the same logical call flow (no intervening reset) throws InvalidOperationException - a resolved caller must never change mid-request.</summary>
    [Fact]
    public void SetCurrent_CalledTwiceInSameFlow_ThrowsInvalidOperationException()
    {
        var sut = new CallerContextAccessor();
        sut.SetCurrent(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => sut.SetCurrent(Guid.NewGuid()));
    }

    /// <summary>ResetForTesting restores a genuinely clean slate: CurrentUserId throws again afterward, and a fresh SetCurrent call succeeds rather than being rejected as a second call.</summary>
    [Fact]
    public void ResetForTesting_RestoresCleanSlate_AllowingSetCurrentAgain()
    {
        var sut = new CallerContextAccessor();
        sut.SetCurrent(Guid.NewGuid());

        CallerContextAccessor.ResetForTesting();

        Assert.Throws<InvalidOperationException>(() => _ = sut.CurrentUserId);

        var newUserId = Guid.NewGuid();
        sut.SetCurrent(newUserId);
        Assert.Equal(newUserId, sut.CurrentUserId);
    }
}
