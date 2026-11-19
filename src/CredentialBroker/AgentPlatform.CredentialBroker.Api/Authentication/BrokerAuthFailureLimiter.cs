// File: BrokerAuthFailureLimiter.cs
// The rate limit on FAILED authentications at the Credential Broker (build-connector-credentials, CC-F04). It is the framework's own
// System.Threading.RateLimiting (a partitioned fixed-window limiter; no package): each source group (IPv4 address, or IPv6 /64) may fail authentication
// ServiceAuth:FailureRateLimitPermits times per window; beyond that the request is answered 429 with Retry-After and does NO audit and log work.
// Only failures spend permits: a request that authenticates is never throttled by this limiter, so a flood of bad tokens from one network cannot slow
// the Runner's valid lease requests, and the expensive work of a bad request (audit queue, log line) is bounded per source.

namespace AgentPlatform.CredentialBroker.Api.Authentication;

using System.Threading.RateLimiting;

using AgentPlatform.CredentialBroker.Application.Services;

/// <summary>Per-source budget of failed authentications.</summary>
public sealed class BrokerAuthFailureLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string>? _limiter;

    /// <summary>Creates the limiter.</summary>
    /// <param name="options">The settings; a permit limit of 0 or less disables the limiter.</param>
    public BrokerAuthFailureLimiter(BrokerServiceAuthOptions options)
    {
        WindowSeconds = Math.Max(1, options.FailureRateLimitWindowSeconds);
        if (options.FailureRateLimitPermits <= 0)
        {
            return;
        }

        var permits = options.FailureRateLimitPermits;
        var window = TimeSpan.FromSeconds(WindowSeconds);
        _limiter = PartitionedRateLimiter.Create<string, string>(source => RateLimitPartition.GetFixedWindowLimiter(
            source,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = window, QueueLimit = 0, AutoReplenishment = true }));
    }

    /// <summary>Gets the window length in seconds (the Retry-After value of a throttled answer).</summary>
    public int WindowSeconds { get; }

    /// <summary>Spends one failed-authentication permit for a source.</summary>
    /// <param name="remoteAddress">The remote address text (the connection's, never a header).</param>
    /// <returns>True while the source is within budget; false once it is throttled.</returns>
    public bool TryAcquire(string? remoteAddress)
    {
        if (_limiter is null)
        {
            return true;
        }

        using var lease = _limiter.AttemptAcquire(SourceAddressGroup.Of(remoteAddress), 1);
        return lease.IsAcquired;
    }

    /// <inheritdoc/>
    public void Dispose() => _limiter?.Dispose();
}
