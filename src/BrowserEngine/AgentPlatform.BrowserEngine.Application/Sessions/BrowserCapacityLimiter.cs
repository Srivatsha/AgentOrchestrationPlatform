// File: BrowserCapacityLimiter.cs
// Concurrent-session limits (BE-C44): per Runner, per tenant and per run, counted over the live sessions plus the launches in flight so two simultaneous open_browser
// calls cannot both slip under a limit. A limit hit BEFORE any browser is launched is BROWSER_BUSY (retryable: nothing was started). The reservation is released when
// the launch fails or the session closes. The memory-floor check and the per-session byte budget are part 2.

using AgentPlatform.BrowserEngine.Domain;

namespace AgentPlatform.BrowserEngine.Application.Sessions;

/// <summary>A held slot; dispose to release it.</summary>
public sealed class BrowserCapacityReservation : IDisposable
{
    private readonly Action _release;
    private int _released;

    /// <summary>Creates a reservation.</summary>
    /// <param name="release">Called once at dispose.</param>
    public BrowserCapacityReservation(Action release) => _release = release;

    /// <summary>Releases the slot (once).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _release();
        }
    }
}

/// <summary>Reserves launch slots under the engine's concurrency limits.</summary>
public sealed class BrowserCapacityLimiter
{
    private readonly BrowserEngineOptions _options;
    private readonly BrowserSessionRegistry _registry;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, int> _pendingByTenant = new();
    private readonly Dictionary<Guid, int> _pendingByRun = new();
    private int _pendingTotal;

    /// <summary>Creates the limiter.</summary>
    /// <param name="options">The engine options (limits can only be lowered).</param>
    /// <param name="registry">The live sessions.</param>
    public BrowserCapacityLimiter(BrowserEngineOptions options, BrowserSessionRegistry registry)
    {
        _options = options;
        _registry = registry;
    }

    /// <summary>Tries to reserve one launch slot.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <returns>The reservation, or null when a per-Runner, per-tenant or per-run limit is reached.</returns>
    public BrowserCapacityReservation? TryReserve(Guid tenantId, Guid runId)
    {
        lock (_gate)
        {
            var tenantPending = _pendingByTenant.GetValueOrDefault(tenantId);
            var runPending = _pendingByRun.GetValueOrDefault(runId);
            if (_registry.Count + _pendingTotal >= _options.EffectiveSessionsPerRunner()
                || _registry.CountForTenant(tenantId) + tenantPending >= _options.EffectiveSessionsPerTenant()
                || _registry.CountForRun(runId) + runPending >= _options.EffectiveSessionsPerRun())
            {
                return null;
            }

            _pendingTotal++;
            _pendingByTenant[tenantId] = tenantPending + 1;
            _pendingByRun[runId] = runPending + 1;
        }

        return new BrowserCapacityReservation(() =>
        {
            lock (_gate)
            {
                _pendingTotal--;
                Decrement(_pendingByTenant, tenantId);
                Decrement(_pendingByRun, runId);
            }
        });
    }

    /// <summary>Lowers a pending count and drops the key at zero.</summary>
    private static void Decrement(Dictionary<Guid, int> map, Guid key)
    {
        if (map.TryGetValue(key, out var count))
        {
            if (count <= 1)
            {
                map.Remove(key);
            }
            else
            {
                map[key] = count - 1;
            }
        }
    }
}
