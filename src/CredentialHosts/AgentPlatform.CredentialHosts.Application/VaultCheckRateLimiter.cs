// File: VaultCheckRateLimiter.cs
// The in-memory limiter of "Check the vault now" requests (build-project-connections R3-B3): 10 per user per 10 minutes and 60 per tenant per hour. It reuses the sliding-window limiter of the login
// routes with its own limits and its own windows (a separate instance, so checks never use up a user's login budget). One process only, like the login limiter; the one-Pending-row-per-pair
// index and the Broker's bounded batches are the controls that do not depend on it. An attempt that is refused is not recorded.

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Sliding-window limiter of vault check requests.</summary>
public sealed class SlidingWindowVaultCheckRateLimiter : IVaultCheckRateLimiter
{
    private readonly SlidingWindowLoginRateLimiter _inner;

    /// <summary>Creates the limiter.</summary>
    /// <param name="time">The clock.</param>
    /// <param name="perUser">Requests allowed per user per window (default 10).</param>
    /// <param name="userWindow">The per-user window (default 10 minutes).</param>
    /// <param name="perTenant">Requests allowed per tenant per window (default 60).</param>
    /// <param name="tenantWindow">The per-tenant window (default 1 hour).</param>
    public SlidingWindowVaultCheckRateLimiter(TimeProvider time, int perUser = 10, TimeSpan? userWindow = null, int perTenant = 60, TimeSpan? tenantWindow = null)
    {
        _inner = new SlidingWindowLoginRateLimiter(time, perUser, userWindow ?? TimeSpan.FromMinutes(10), perTenant, tenantWindow ?? TimeSpan.FromHours(1));
    }

    /// <inheritdoc/>
    /// <remarks>Steps: ask the sliding window (user and tenant); a refused request is not recorded.</remarks>
    public bool TryAcquire(Guid tenantId, Guid userId) => _inner.TryAcquire(tenantId, userId);
}
