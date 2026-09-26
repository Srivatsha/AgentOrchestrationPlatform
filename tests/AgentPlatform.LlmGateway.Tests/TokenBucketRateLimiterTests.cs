// File: TokenBucketRateLimiterTests.cs
// Real tests of TokenBucketRateLimiter - no mocking, exercising the actual
// System.Threading.RateLimiting.TokenBucketRateLimiter this class wraps, proving the Deliverable
// ("per-provider token-bucket limits with queued backoff, not immediate failure, up to a
// configured max wait") for real.

using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

using Microsoft.Extensions.Options;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class TokenBucketRateLimiterTests
{
    /// <summary>Builds a real <see cref="TokenBucketRateLimiter"/> over a single default rate-limit configuration.</summary>
    /// <param name="burstCapacity">The bucket's maximum token capacity.</param>
    /// <param name="tokensPerPeriod">Tokens replenished per one-second period.</param>
    /// <param name="queueLimit">How many callers may queue waiting for a token.</param>
    /// <returns>The constructed limiter.</returns>
    private static TokenBucketRateLimiter CreateLimiter(int burstCapacity, int tokensPerPeriod, int queueLimit = 10)
    {
        var options = new LlmGatewayOptions
        {
            DefaultRateLimit = new RateLimitSettings(TokensPerPeriod: tokensPerPeriod, BurstCapacity: burstCapacity, QueueLimit: queueLimit)
        };
        return new TokenBucketRateLimiter(Options.Create(options));
    }

    /// <summary>Acquisitions within the bucket's burst capacity all succeed immediately, with no queuing needed.</summary>
    [Fact]
    public async Task TryAcquireAsync_WithinBurstCapacity_SucceedsImmediately()
    {
        using var limiter = CreateLimiter(burstCapacity: 3, tokensPerPeriod: 1);

        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    /// <summary>Exhausting the burst then waiting for replenishment (queued backoff) still succeeds, rather than failing immediately.</summary>
    [Fact]
    public async Task TryAcquireAsync_BurstExhausted_QueuesAndSucceedsOnceReplenished()
    {
        using var limiter = CreateLimiter(burstCapacity: 1, tokensPerPeriod: 5); // replenishes 5/sec, so a 1-second wait is ample

        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
        // The bucket is now empty; this call must queue (not fail immediately) and succeed once the next replenishment tick lands within maxWait.
        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
    }

    /// <summary>A maxWait shorter than the time to replenish produces a graceful false, not an exception.</summary>
    [Fact]
    public async Task TryAcquireAsync_MaxWaitElapsesBeforeReplenishment_ReturnsFalse_DoesNotThrow()
    {
        using var limiter = CreateLimiter(burstCapacity: 1, tokensPerPeriod: 1); // replenishes 1/sec

        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(5), CancellationToken.None));
        var acquired = await limiter.TryAcquireAsync("providerA", TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.False(acquired);
    }

    /// <summary>Two different provider ids draw from independent buckets - exhausting one never affects the other.</summary>
    [Fact]
    public async Task TryAcquireAsync_DifferentProviders_HaveIndependentBuckets()
    {
        using var limiter = CreateLimiter(burstCapacity: 1, tokensPerPeriod: 1);

        Assert.True(await limiter.TryAcquireAsync("providerA", TimeSpan.FromSeconds(1), CancellationToken.None));
        Assert.True(await limiter.TryAcquireAsync("providerB", TimeSpan.FromSeconds(1), CancellationToken.None));
    }
}
