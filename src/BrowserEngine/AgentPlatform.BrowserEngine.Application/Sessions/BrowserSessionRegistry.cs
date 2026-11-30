// File: BrowserSessionRegistry.cs
// The worker's in-memory table of live browser sessions (BE-C16, BE-C17, BE-C42). Session affinity is simply that: the table lives in this process, so a step that
// lands on another worker, or after a restart, finds nothing and fails BROWSER_SESSION_LOST (non-retryable); a lost session is NEVER reopened silently.
//   * The handle is 128 bits from a CSPRNG, "bs_" + 22 base64url characters. It carries no meaning and is never derivable from a run id or a connection id.
//   * Every entry is bound to (tenant, project, run, connection, revision, worker instance). A call must present the same tenant, project, run and connection:
//     any mismatch, an unknown handle and a malformed handle give ONE identical answer (a miss), so a handle taken from another run's step details learns nothing.
//   * Logs carry only the first 8 characters of a handle (LogLabel).
// The registry holds no secrets and no page data. Closing a session (engine, proxy, profile folder) is the session service's job; here an entry is only added, found,
// listed and removed.

using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace AgentPlatform.BrowserEngine.Application.Sessions;

/// <summary>How long a session lives.</summary>
public enum BrowserSessionMode
{
    /// <summary>Until the run ends (the default).</summary>
    PerRun = 0,

    /// <summary>Until the node that opened it ends.</summary>
    PerNode = 1,
}

/// <summary>What a session is bound to.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="ProjectId">The run's project (from the run's own records).</param>
/// <param name="RunId">The run.</param>
/// <param name="ConnectionId">The pinned connection.</param>
public sealed record BrowserSessionBinding(Guid TenantId, Guid ProjectId, Guid RunId, Guid ConnectionId);

/// <summary>One live session in the registry.</summary>
public sealed class BrowserSessionEntry
{
    /// <summary>Creates an entry.</summary>
    /// <param name="handle">The session handle.</param>
    /// <param name="binding">What it is bound to.</param>
    /// <param name="revisionId">The connection revision it was opened from.</param>
    /// <param name="nodeId">The node that opened it (for per-node mode).</param>
    /// <param name="mode">Per run or per node.</param>
    /// <param name="session">The engine session.</param>
    /// <param name="profileDirectory">The profile folder to delete at close.</param>
    /// <param name="stopProxy">Stops the session's proxy.</param>
    /// <param name="observer">The session's outbound observer.</param>
    /// <param name="openedUtc">When it opened.</param>
    public BrowserSessionEntry(
        string handle, BrowserSessionBinding binding, Guid revisionId, string nodeId, BrowserSessionMode mode, IBrowserSession session, string profileDirectory,
        Func<Task> stopProxy, Network.EgressObserver observer, DateTime openedUtc)
    {
        Handle = handle;
        Binding = binding;
        RevisionId = revisionId;
        NodeId = nodeId;
        Mode = mode;
        Session = session;
        ProfileDirectory = profileDirectory;
        StopProxy = stopProxy;
        Observer = observer;
        OpenedUtc = openedUtc;
        LastUsedUtc = openedUtc;
    }

    /// <summary>The handle.</summary>
    public string Handle { get; }

    /// <summary>The binding.</summary>
    public BrowserSessionBinding Binding { get; }

    /// <summary>The revision it was opened from.</summary>
    public Guid RevisionId { get; }

    /// <summary>The node that opened it.</summary>
    public string NodeId { get; }

    /// <summary>The lifetime mode.</summary>
    public BrowserSessionMode Mode { get; }

    /// <summary>The engine session.</summary>
    public IBrowserSession Session { get; }

    /// <summary>The profile folder.</summary>
    public string ProfileDirectory { get; }

    /// <summary>Stops the proxy of this session.</summary>
    public Func<Task> StopProxy { get; }

    /// <summary>The session's outbound observer.</summary>
    public Network.EgressObserver Observer { get; }

    /// <summary>When the session opened.</summary>
    public DateTime OpenedUtc { get; }

    /// <summary>When the session was last used (idle timeout).</summary>
    public DateTime LastUsedUtc { get; set; }

    /// <summary>Serialises commands: one at a time per session.</summary>
    public SemaphoreSlim Gate { get; } = new(1, 1);

    /// <summary>Only the first 8 characters of the handle, for log lines (BE-C16).</summary>
    public string LogLabel => Handle.Length <= 8 ? Handle : Handle[..8];
}

/// <summary>The in-memory table of live sessions.</summary>
public sealed class BrowserSessionRegistry
{
    private const string Prefix = "bs_";
    private readonly ConcurrentDictionary<string, BrowserSessionEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>Makes a new unguessable handle: "bs_" and 22 base64url characters of 128 random bits.</summary>
    /// <returns>The handle.</returns>
    public static string NewHandle()
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);
        return Prefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The number of live sessions.</summary>
    public int Count => _entries.Count;

    /// <summary>Counts live sessions of a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>The count.</returns>
    public int CountForTenant(Guid tenantId) => _entries.Values.Count(e => e.Binding.TenantId == tenantId);

    /// <summary>Counts live sessions of a run.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The count.</returns>
    public int CountForRun(Guid runId) => _entries.Values.Count(e => e.Binding.RunId == runId);

    /// <summary>Adds an entry.</summary>
    /// <param name="entry">The entry.</param>
    public void Add(BrowserSessionEntry entry)
    {
        if (!_entries.TryAdd(entry.Handle, entry))
        {
            throw new InvalidOperationException("A session handle collided.");
        }
    }

    /// <summary>Finds a session for a call. A miss has one shape whatever the reason (BE-C16).</summary>
    /// <param name="handle">The handle the call presented (may be null, malformed or random).</param>
    /// <param name="context">The call context: tenant, project, run and connection from the validated run and the pinned tool.</param>
    /// <param name="entry">The entry on a hit.</param>
    /// <returns>True only when the handle exists and every context value matches.</returns>
    public bool TryGet(string? handle, BrowserSessionBinding context, out BrowserSessionEntry entry)
    {
        entry = null!;
        if (handle is null || handle.Length > 64 || !_entries.TryGetValue(handle, out var found))
        {
            return false;
        }

        if (found.Binding != context)
        {
            return false;
        }

        entry = found;
        return true;
    }

    /// <summary>Finds the one open session of a run for a connection, when the call named no handle.</summary>
    /// <param name="context">The call context.</param>
    /// <param name="entry">The entry when exactly one matches.</param>
    /// <returns>True when exactly one live session of this context exists.</returns>
    public bool TryGetOnlyForContext(BrowserSessionBinding context, out BrowserSessionEntry entry)
    {
        var matches = _entries.Values.Where(e => e.Binding == context).Take(2).ToList();
        entry = matches.Count == 1 ? matches[0] : null!;
        return matches.Count == 1;
    }

    private const int MaxLostMarkers = 1000;
    private readonly ConcurrentDictionary<string, BrowserSessionBinding> _lostHandles = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _lostNodes = new(StringComparer.Ordinal);

    /// <summary>Remembers that a session's browser was lost and the session was already closed, so a later call that names the handle (or, with no handle, the same run and connection) is answered as a lost browser (a platform fault) and not as "no such session". Only the handle and its binding are kept; the markers of a run are dropped at run end and the whole table is bounded.</summary>
    /// <param name="handle">The lost session's handle.</param>
    /// <param name="binding">What it was bound to.</param>
    /// <param name="nodeId">The node whose PerNode session was lost, or null for a PerRun session (its marker lives until the run ends or a new session opens for the connection).</param>
    public void MarkLost(string handle, BrowserSessionBinding binding, string? nodeId = null)
    {
        if (_lostHandles.Count >= MaxLostMarkers)
        {
            _lostHandles.Clear();
            _lostNodes.Clear();
        }

        _lostHandles[handle] = binding;
        if (nodeId is null)
        {
            _lostNodes.TryRemove(handle, out _);
        }
        else
        {
            _lostNodes[handle] = nodeId;
        }
    }

    /// <summary>Tells whether a call refers to a session whose browser was lost.</summary>
    /// <param name="handle">The handle the call presented, or null.</param>
    /// <param name="context">The call context.</param>
    /// <returns>True when the handle was marked lost for exactly this context, or, with no handle, any lost marker has this context.</returns>
    public bool WasLost(string? handle, BrowserSessionBinding context) =>
        handle is null ? _lostHandles.Values.Any(b => b == context) : handle.Length <= 64 && _lostHandles.TryGetValue(handle, out var found) && found == context;

    /// <summary>Drops the lost markers of a context (a new session was opened for it) or of a whole run (the run ended).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="connectionId">The connection, or null for every marker of the run.</param>
    public void ForgetLost(Guid runId, Guid? connectionId = null)
    {
        foreach (var pair in _lostHandles.Where(p => p.Value.RunId == runId && (connectionId is null || p.Value.ConnectionId == connectionId)).ToList())
        {
            _lostHandles.TryRemove(pair.Key, out _);
            _lostNodes.TryRemove(pair.Key, out _);
        }
    }

    /// <summary>Drops the lost markers of the PerNode sessions one node lost, because the node ended: a LATER node of the same run that calls a browser tool with no session must be told the plain model-recoverable "no session" refusal, not a platform fault left over from this node.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node that ended.</param>
    /// <remarks>Steps: find the markers of this run whose recorded node is this node (PerRun markers carry no node and stay); remove each from both tables.</remarks>
    public void ForgetLostForNode(Guid runId, string nodeId)
    {
        foreach (var pair in _lostNodes.Where(p => p.Value == nodeId && _lostHandles.TryGetValue(p.Key, out var b) && b.RunId == runId).ToList())
        {
            _lostHandles.TryRemove(pair.Key, out _);
            _lostNodes.TryRemove(pair.Key, out _);
        }
    }

    /// <summary>Removes an entry (the caller closes it).</summary>
    /// <param name="handle">The handle.</param>
    /// <returns>The removed entry, or null when it was already gone.</returns>
    public BrowserSessionEntry? Remove(string handle) => _entries.TryRemove(handle, out var removed) ? removed : null;

    /// <summary>Lists the live sessions of a run.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>A snapshot.</returns>
    public IReadOnlyList<BrowserSessionEntry> ForRun(Guid runId) => _entries.Values.Where(e => e.Binding.RunId == runId).ToList();

    /// <summary>Lists the per-node sessions a node opened.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <returns>A snapshot.</returns>
    public IReadOnlyList<BrowserSessionEntry> ForNode(Guid runId, string nodeId) =>
        _entries.Values.Where(e => e.Binding.RunId == runId && e.Mode == BrowserSessionMode.PerNode && e.NodeId == nodeId).ToList();

    /// <summary>Lists every live session (shutdown).</summary>
    /// <returns>A snapshot.</returns>
    public IReadOnlyList<BrowserSessionEntry> All() => _entries.Values.ToList();

    /// <summary>Lists the sessions that outlived their idle time or their maximum lifetime.</summary>
    /// <param name="nowUtc">The current time.</param>
    /// <param name="idle">The idle timeout.</param>
    /// <param name="lifetime">The maximum lifetime.</param>
    /// <returns>Each expired entry with the reason (idle or lifetime).</returns>
    public IReadOnlyList<(BrowserSessionEntry Entry, string Reason)> Expired(DateTime nowUtc, TimeSpan idle, TimeSpan lifetime)
    {
        var expired = new List<(BrowserSessionEntry, string)>();
        foreach (var entry in _entries.Values)
        {
            if (nowUtc - entry.OpenedUtc >= lifetime)
            {
                expired.Add((entry, "lifetime"));
            }
            else if (nowUtc - entry.LastUsedUtc >= idle)
            {
                expired.Add((entry, "idle"));
            }
        }

        return expired;
    }
}
