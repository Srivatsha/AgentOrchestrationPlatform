// File: ProviderKeyCache.cs
// The in-process, short-lived cache of resolved provider keys. A singleton: every call in the process
// shares it. Entries live at most the configured time to live (30 seconds by default), so a key changed
// or deleted in ANOTHER process is picked up within that time; a change made in THIS process clears the
// affected entries at once through Invalidate. The cache holds plaintext only inside ProviderCredential
// objects, which never print their value. Only successful resolutions are cached, never a "missing" answer.
// A generation counter changes on every Invalidate; Set refuses an entry whose loader started before the
// last invalidation, so a resolve that read the old key cannot repopulate the cache after a delete/replace.

using System.Collections.Concurrent;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>Thread-safe TTL cache of resolved keys per (tenant, project, provider).</summary>
public sealed class ProviderKeyCache : IProviderKeyCache
{
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Project, string Provider), (ResolvedProviderKey Key, DateTimeOffset ExpiresAt)> _entries = new();
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly object _gate = new();
    private long _generation;

    /// <summary>Creates the cache.</summary>
    /// <param name="time">The clock (replaceable in tests).</param>
    /// <param name="ttl">How long an entry may be served; callers should keep this at 30 seconds or less.</param>
    public ProviderKeyCache(TimeProvider time, TimeSpan ttl)
    {
        _time = time;
        _ttl = ttl;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look the entry up by (tenant, project or the empty id, provider).
    /// 2. If it has expired, remove it and report a miss.
    /// </remarks>
    public ResolvedProviderKey? TryGet(Guid tenantId, Guid? projectId, string providerId)
    {
        var cacheKey = (tenantId, projectId ?? Guid.Empty, providerId);
        if (!_entries.TryGetValue(cacheKey, out var entry))
        {
            return null;
        }

        if (entry.ExpiresAt <= _time.GetUtcNow())
        {
            _entries.TryRemove(cacheKey, out _);
            return null;
        }

        return entry.Key;
    }

    /// <inheritdoc/>
    public long Generation => Interlocked.Read(ref _generation);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 0. Under the gate (shared with Invalidate), drop the entry when a generation was given and it is no longer current.
    /// 1. Sweep expired entries when the cache has grown past 256 entries, so it cannot grow without bound.
    /// 2. Store the key with an expiry of now plus the time to live.
    /// </remarks>
    public bool Set(Guid tenantId, Guid? projectId, string providerId, ResolvedProviderKey key, long? generationAtStart = null)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (generationAtStart is { } started && started != _generation)
            {
                return false;
            }

            if (_entries.Count > 256)
            {
                foreach (var pair in _entries.Where(p => p.Value.ExpiresAt <= now).ToList())
                {
                    _entries.TryRemove(pair.Key, out _);
                }
            }

            _entries[(tenantId, projectId ?? Guid.Empty, providerId)] = (key, now + _ttl);
            return true;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Under the gate, advance the generation so in-flight loaders cannot store what they read earlier.
    /// 2. Remove every entry of the tenant (all projects), and of the given provider only when one is named.
    /// </remarks>
    public void Invalidate(Guid tenantId, string? providerId)
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            foreach (var cacheKey in _entries.Keys.Where(k => k.Tenant == tenantId && (providerId is null || k.Provider == providerId)).ToList())
            {
                _entries.TryRemove(cacheKey, out _);
            }
        }
    }
}
