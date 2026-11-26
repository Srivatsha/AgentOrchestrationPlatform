// File: CredentialLoginRateLimiter.cs
// The in-memory sliding-window limiter of login writes (build-browser-connection-wizard A4): 10 attempts per user per 10 minutes and 30 per tenant per hour by default (threat note
// abuse case "rate abuse"). One process only: with several Platform API instances each keeps its own windows, so the effective limit is the sum (a residual risk recorded in the
// threat note; the audit trail and the required Granted row remain the control). An attempt that is refused is not recorded, so a blocked caller does not extend their own wait.

using System.Collections.Concurrent;

namespace AgentPlatform.CredentialHosts.Application;

/// <summary>Sliding-window rate limiter keyed by user and by tenant.</summary>
public sealed class SlidingWindowLoginRateLimiter : ICredentialLoginRateLimiter
{
    private readonly TimeProvider _time;
    private readonly int _perUser;
    private readonly TimeSpan _userWindow;
    private readonly int _perTenant;
    private readonly TimeSpan _tenantWindow;
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _users = new();
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _tenants = new();
    private readonly ConcurrentDictionary<Guid, Queue<DateTimeOffset>> _refusals = new();
    private readonly int _perUserRefusals;
    private readonly TimeSpan _refusalWindow;
    private readonly object _gate = new();

    /// <summary>Creates the limiter.</summary>
    /// <param name="time">The clock.</param>
    /// <param name="perUser">Attempts allowed per user per <paramref name="userWindow"/> (default 10).</param>
    /// <param name="userWindow">The per-user window (default 10 minutes).</param>
    /// <param name="perTenant">Attempts allowed per tenant per <paramref name="tenantWindow"/> (default 30).</param>
    /// <param name="tenantWindow">The per-tenant window (default 1 hour).</param>
    /// <param name="perUserRefusals">Refused attempts allowed per user per <paramref name="refusalWindow"/> (default 30, SE-L05).</param>
    /// <param name="refusalWindow">The refused-attempt window (default 10 minutes).</param>
    public SlidingWindowLoginRateLimiter(
        TimeProvider time, int perUser = 10, TimeSpan? userWindow = null, int perTenant = 30, TimeSpan? tenantWindow = null, int perUserRefusals = 30, TimeSpan? refusalWindow = null)
    {
        _perUserRefusals = perUserRefusals;
        _refusalWindow = refusalWindow ?? TimeSpan.FromMinutes(10);
        _time = time;
        _perUser = perUser;
        _userWindow = userWindow ?? TimeSpan.FromMinutes(10);
        _perTenant = perTenant;
        _tenantWindow = tenantWindow ?? TimeSpan.FromHours(1);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Under one lock, drop the timestamps that fell out of each window.
    /// 2. Refuse when the user's or the tenant's window is full (nothing is recorded).
    /// 3. Otherwise record the attempt in both windows and allow it.
    /// </remarks>
    public bool TryAcquire(Guid tenantId, Guid userId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var user = _users.GetOrAdd(userId, _ => new Queue<DateTimeOffset>());
            var tenant = _tenants.GetOrAdd(tenantId, _ => new Queue<DateTimeOffset>());
            Trim(user, now - _userWindow);
            Trim(tenant, now - _tenantWindow);
            if (user.Count >= _perUser || tenant.Count >= _perTenant)
            {
                return false;
            }

            user.Enqueue(now);
            tenant.Enqueue(now);
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: under the lock, drop the user's refusals that fell out of the window and compare the rest with the budget. Nothing is recorded here.</remarks>
    public bool RefusalBudgetExhausted(Guid userId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var queue = _refusals.GetOrAdd(userId, _ => new Queue<DateTimeOffset>());
            Trim(queue, now - _refusalWindow);
            return queue.Count >= _perUserRefusals;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: under the lock, record the time of the refusal in the user's window.</remarks>
    public void RecordRefusal(Guid userId)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            _refusals.GetOrAdd(userId, _ => new Queue<DateTimeOffset>()).Enqueue(now);
        }
    }

    /// <summary>Drops timestamps at or before the cut-off.</summary>
    /// <param name="queue">The window.</param>
    /// <param name="cutoff">The oldest time still inside the window.</param>
    private static void Trim(Queue<DateTimeOffset> queue, DateTimeOffset cutoff)
    {
        while (queue.Count > 0 && queue.Peek() <= cutoff)
        {
            queue.Dequeue();
        }
    }
}
