// File: EgressObserver.cs
// What a session learns about its own outbound traffic (BE-C05, BE-C26, BE-C44). The egress proxy and the route layer report every refusal here; the session reads
// the counter to map a failed navigation to OUTBOUND_BLOCKED, and the session close record carries the totals. Refusals are COALESCED per host: the first refusal of
// a host is written to the log once (host only, never a URL, path or query, BE-C26), later ones only count. Nothing here ever holds a URL or page content.

using System.Collections.Concurrent;

namespace AgentPlatform.BrowserEngine.Application.Network;

/// <summary>Counts and coalesces one session's outbound refusals and bytes.</summary>
public sealed class EgressObserver
{
    private readonly ConcurrentDictionary<string, int> _refusedByHost = new(StringComparer.Ordinal);
    private long _refusedTotal;
    private long _bytes;
    private long _connectAttempts;

    /// <summary>Raised the first time a host is refused in this session, with the host and the fixed reason. Used for the one coalesced log line.</summary>
    public event Action<string, string>? FirstRefusalOfHost;

    /// <summary>The number of refused requests so far (every host).</summary>
    public long RefusedTotal => Interlocked.Read(ref _refusedTotal);

    /// <summary>The number of connection attempts the proxy saw (allowed or refused), including requests no page caused.</summary>
    public long ConnectAttempts => Interlocked.Read(ref _connectAttempts);

    /// <summary>The bytes relayed in both directions so far.</summary>
    public long Bytes => Interlocked.Read(ref _bytes);

    /// <summary>A snapshot of refusals per host (the coalesced counts).</summary>
    public IReadOnlyDictionary<string, int> RefusedByHost => new Dictionary<string, int>(_refusedByHost, StringComparer.Ordinal);

    /// <summary>Records that the proxy saw a connection attempt.</summary>
    public void RecordAttempt() => Interlocked.Increment(ref _connectAttempts);

    /// <summary>Records one refusal.</summary>
    /// <param name="host">The normalised host (empty when invalid).</param>
    /// <param name="reason">The fixed reason code.</param>
    public void RecordRefusal(string host, string reason)
    {
        Interlocked.Increment(ref _refusedTotal);
        var key = string.IsNullOrEmpty(host) ? "(invalid)" : host;
        var first = false;
        _refusedByHost.AddOrUpdate(key, _ => { first = true; return 1; }, (_, count) => count + 1);
        if (first)
        {
            FirstRefusalOfHost?.Invoke(key, reason);
        }
    }

    /// <summary>Adds relayed bytes.</summary>
    /// <param name="count">The byte count.</param>
    public void AddBytes(long count) => Interlocked.Add(ref _bytes, count);

    /// <summary>Gets or sets the per-session byte budget (BE-C44); once the relayed bytes pass it, the proxy closes tunnels and the session reports BROWSER_RESOURCE_LIMIT.</summary>
    public long ByteBudget { get; set; } = long.MaxValue;

    /// <summary>Gets whether the relayed bytes passed the budget.</summary>
    public bool BudgetExceeded => Interlocked.Read(ref _bytes) > ByteBudget;
}
