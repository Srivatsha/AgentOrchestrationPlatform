// File: TokenBucketRateLimiter.cs
// The real IRateLimiter implementation, backed by the in-box System.Threading.RateLimiting
// package's TokenBucketRateLimiter - a well-tested, actively maintained .NET runtime library
// (not a bespoke reinvention), satisfying this chunk's Deliverable ("per-provider token-bucket
// limits with queued backoff, not immediate failure, up to a configured max wait") and the OWASP
// A06 guidance in middleware-api-agent.md ("check for known-vulnerable package versions before
// adding a dependency"). One bucket is created lazily per provider id the first time it's asked
// for, and cached for the process's lifetime.

using System.Collections.Concurrent;
using System.Threading.RateLimiting;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Options;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Per-provider token-bucket rate limiter, using .NET's own <see cref="System.Threading.RateLimiting.TokenBucketRateLimiter"/>
/// with a queued-wait acquisition mode so a caller backs off instead of failing immediately.
/// </summary>
public sealed class TokenBucketRateLimiter : IRateLimiter, IDisposable
{
    private readonly ConcurrentDictionary<string, System.Threading.RateLimiting.TokenBucketRateLimiter> _buckets = new();
    private readonly LlmGatewayOptions _options;

    /// <summary>Creates the limiter, reading per-token-bucket configuration from <see cref="LlmGatewayOptions"/>.</summary>
    /// <param name="options">The Gateway's configured rate-limit settings.</param>
    public TokenBucketRateLimiter(IOptions<LlmGatewayOptions> options)
    {
        _options = options.Value;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Get-or-create this provider's bucket, sized per the configured tokens-per-second and
    ///    burst capacity (lazily, so a provider never named in configuration still gets a sane
    ///    default bucket rather than an exception).
    /// 2. Attempt to acquire one permit, queued (not immediate-fail) up to maxWait, using a
    ///    linked CancellationTokenSource so the wait itself is bounded even though the underlying
    ///    RateLimiter API only accepts a CancellationToken, not a timeout parameter directly.
    /// 3. Return whether a lease was actually acquired before the wait elapsed or was cancelled.
    /// </remarks>
    public async Task<bool> TryAcquireAsync(string providerId, TimeSpan maxWait, CancellationToken ct)
    {
        var bucket = _buckets.GetOrAdd(providerId, CreateBucketFor);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(maxWait);

        try
        {
            using var lease = await bucket.AcquireAsync(permitCount: 1, timeoutCts.Token).ConfigureAwait(false);
            return lease.IsAcquired;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The linked token's own CancelAfter fired (maxWait elapsed), not the caller's ct -
            // this is the expected "still rate-limited after waiting" outcome, not a fault.
            return false;
        }
    }

    /// <summary>Builds a fresh bucket for a provider, using its configured limits or the Gateway-wide default.</summary>
    /// <param name="providerId">The provider id the new bucket is scoped to.</param>
    /// <returns>A queue-mode <see cref="System.Threading.RateLimiting.TokenBucketRateLimiter"/> sized per configuration.</returns>
    private System.Threading.RateLimiting.TokenBucketRateLimiter CreateBucketFor(string providerId)
    {
        var limits = _options.RateLimits.TryGetValue(providerId, out var configured)
            ? configured
            : _options.DefaultRateLimit;

        return new System.Threading.RateLimiting.TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = limits.BurstCapacity,
            TokensPerPeriod = limits.TokensPerPeriod,
            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = limits.QueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            AutoReplenishment = true
        });
    }

    /// <summary>Disposes every provider bucket created over this limiter's lifetime.</summary>
    public void Dispose()
    {
        foreach (var bucket in _buckets.Values)
        {
            bucket.Dispose();
        }
    }
}
