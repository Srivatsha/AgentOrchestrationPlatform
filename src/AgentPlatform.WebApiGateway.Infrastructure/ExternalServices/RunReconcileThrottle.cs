// File: RunReconcileThrottle.cs
// Limits how often a tenant at quota pays for reconciling its active runs. Each reconcile is one
// row read and one engine read per active run, and a client or schedule retrying at quota would
// otherwise repeat all of it on every attempt, while holding that tenant's run-start lock.
// A singleton in memory: per-instance limiting is enough, because this bounds work rather than
// enforcing a rule, and a restart only costs one extra reconcile.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Allows one active-run reconcile per tenant per interval.</summary>
public sealed class RunReconcileThrottle
{
    /// <summary>Short enough that a finished run frees its slot within seconds of someone needing it.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <summary>Source of the current time.</summary>
    private readonly TimeProvider _timeProvider;
    /// <summary>Guards <see cref="_lastByTenant"/>; held only for a dictionary lookup.</summary>
    private readonly object _gate = new();
    /// <summary>When each tenant last reconciled.</summary>
    private readonly Dictionary<Guid, DateTimeOffset> _lastByTenant = new();

    /// <summary>Creates the throttle.</summary>
    /// <param name="timeProvider">Source of the current time.</param>
    public RunReconcileThrottle(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Claims this tenant's turn to reconcile.</summary>
    /// <param name="tenantId">The tenant at quota.</param>
    /// <returns><c>true</c> if the caller should reconcile now; <c>false</c> if one ran within the interval.</returns>
    public bool TryAcquire(Guid tenantId)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (_lastByTenant.TryGetValue(tenantId, out var last) && now - last < Interval)
            {
                return false;
            }

            _lastByTenant[tenantId] = now;
            return true;
        }
    }
}
