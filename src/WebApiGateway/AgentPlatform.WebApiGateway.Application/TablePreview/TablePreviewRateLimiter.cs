// File: TablePreviewRateLimiter.cs
// Component: WebApiGateway.Application (build-tabular-file-reading, slice T3b; TF-C23).
// Purpose: the sliding one-minute limits of the table preview: at most N per user AND at most M per tenant (20 and 60 at the platform maximum). In memory
// (the preview stores nothing and the limit is per Platform API process, the same stance as the query-check limiter). A refused attempt is not counted.
// Memory: an entry exists only while it holds a hit younger than the window; empty entries are removed on the next hit for the same key and by a sweep
// every 256 hits, so the tables stay bounded by the number of active users and tenants in one minute.
namespace AgentPlatform.WebApiGateway.Application.TablePreview;

/// <summary>Per-user and per-tenant sliding-window limiter of the table preview.</summary>
public sealed class TablePreviewRateLimiter
{
    /// <summary>The window length.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly object _sync = new();
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _users = new();
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _tenants = new();
    private readonly int _perUser;
    private readonly int _perTenant;
    private readonly TimeProvider _clock;
    private int _hitsSinceSweep;

    /// <summary>Creates the limiter.</summary>
    /// <param name="perUser">Previews per user per window (1 to 20).</param>
    /// <param name="perTenant">Previews per tenant per window (1 to 60).</param>
    /// <param name="clock">The clock (tests control it); null uses the system clock.</param>
    public TablePreviewRateLimiter(int perUser = TablePreviewOptions.PlatformMaxPerUserPerMinute, int perTenant = TablePreviewOptions.PlatformMaxPerTenantPerMinute, TimeProvider? clock = null)
    {
        _perUser = TablePreviewOptions.Lower(perUser, TablePreviewOptions.PlatformMaxPerUserPerMinute);
        _perTenant = TablePreviewOptions.Lower(perTenant, TablePreviewOptions.PlatformMaxPerTenantPerMinute);
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>Counts one preview for a user and tenant, or refuses it.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated token).</param>
    /// <param name="userId">The caller (from the validated token).</param>
    /// <returns>True when admitted; false when the user or the tenant already made the limit in the window.</returns>
    /// <remarks>Steps: under one lock drop hits older than the window for both keys; refuse when either is at its limit (nothing is counted); otherwise record the hit for both; sweep empty entries now and then.</remarks>
    public bool TryHit(Guid tenantId, Guid userId)
    {
        var now = _clock.GetUtcNow();
        lock (_sync)
        {
            var user = Trim(_users, userId, now);
            var tenant = Trim(_tenants, tenantId, now);
            if (user.Count >= _perUser || tenant.Count >= _perTenant)
            {
                return false;
            }

            user.Enqueue(now);
            tenant.Enqueue(now);
            if (++_hitsSinceSweep >= 256)
            {
                _hitsSinceSweep = 0;
                Sweep(_users, now);
                Sweep(_tenants, now);
            }

            return true;
        }
    }

    /// <summary>Gets the queue of a key with the expired hits removed (created when missing).</summary>
    private static Queue<DateTimeOffset> Trim(Dictionary<Guid, Queue<DateTimeOffset>> table, Guid key, DateTimeOffset now)
    {
        if (!table.TryGetValue(key, out var queue))
        {
            queue = new Queue<DateTimeOffset>();
            table[key] = queue;
        }

        while (queue.Count > 0 && now - queue.Peek() > Window)
        {
            queue.Dequeue();
        }

        return queue;
    }

    /// <summary>Removes every key whose newest hit is outside the window.</summary>
    private static void Sweep(Dictionary<Guid, Queue<DateTimeOffset>> table, DateTimeOffset now)
    {
        var stale = table.Where(p => p.Value.Count == 0 || now - p.Value.Last() > Window).Select(p => p.Key).ToList();
        foreach (var key in stale)
        {
            table.Remove(key);
        }
    }
}
