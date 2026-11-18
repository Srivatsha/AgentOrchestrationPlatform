// File: DatabaseTenantRoutingTableProvider.cs
// The real ITenantRoutingTableProvider (spec section 9): reads the calling tenant's routes from llm.Routes and
// llm.RouteChainEntries. A route is an Alias (what an agent version pins) or a ComplexityHint (what a harness
// node names); its chain is ordered by Ordinal and DISABLED entries are skipped. The whole table of a tenant is
// loaded with one query and cached in-process for at most 30 seconds; the routing admin service clears a
// tenant's entry (IRoutingTableCache) right after a change, so the next call in this process uses it, and
// other processes see it within the TTL (a recorded limit).
//
// A tenant with NO rows at all falls back to ConfigurationTenantRoutingTableProvider (appsettings
// LlmRouting:*), unchanged. A tenant with rows uses only its rows: an unknown alias is refused (null), and an
// unknown hint uses the tenant's own "default" hint route, else is denied. Every read filters by TenantId.

using System.Collections.Concurrent;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>Reads tenant routing tables from the database with a short in-process cache.</summary>
public sealed class DatabaseTenantRoutingTableProvider : ITenantRoutingTableProvider, IRoutingTableCache
{
    private const string AliasKind = "Alias";
    private const string HintKind = "ComplexityHint";
    private const string DefaultHint = "default";

    private readonly IDbContextFactory<LlmSettingsDbContext> _factory;
    private readonly ConfigurationTenantRoutingTableProvider _fallback;
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly ConcurrentDictionary<Guid, (TenantSnapshot? Snapshot, DateTimeOffset ExpiresAt)> _cache = new();
    private int _generation;

    /// <summary>Creates the provider.</summary>
    /// <param name="factory">Creates short-lived contexts.</param>
    /// <param name="fallback">The appsettings provider used for a tenant with no routing rows.</param>
    /// <param name="time">The clock.</param>
    /// <param name="ttl">The cache lifetime (at most 30 seconds).</param>
    public DatabaseTenantRoutingTableProvider(
        IDbContextFactory<LlmSettingsDbContext> factory,
        ConfigurationTenantRoutingTableProvider fallback,
        TimeProvider time,
        TimeSpan ttl)
    {
        _factory = factory;
        _fallback = fallback;
        _time = time;
        _ttl = ttl;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Load the tenant's snapshot (cached); with no rows, defer to the appsettings provider.
    /// 2. Use the hint's route; otherwise the tenant's "default" hint route.
    /// 3. With neither, deny by throwing InvalidOperationException (the routing policy turns it into "no provider").
    /// </remarks>
    public async Task<IReadOnlyList<RoutingTableEntry>> GetFallbackChainAsync(Guid tenantId, string complexityHint, CancellationToken ct = default)
    {
        var snapshot = await GetSnapshotAsync(tenantId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return await _fallback.GetFallbackChainAsync(tenantId, complexityHint, ct).ConfigureAwait(false);
        }

        if (snapshot.Hints.TryGetValue(complexityHint, out var chain) || snapshot.Hints.TryGetValue(DefaultHint, out chain))
        {
            return chain;
        }

        throw new InvalidOperationException($"Tenant {tenantId} has a routing table but no route for complexity hint '{complexityHint}' and no 'default' route - denying.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Load the tenant's snapshot (cached); with no rows, defer to the appsettings provider.
    /// 2. Return the alias's chain, or null when the tenant's table has no such alias (the caller refuses the call).
    /// </remarks>
    public async Task<IReadOnlyList<RoutingTableEntry>?> GetAliasChainAsync(Guid tenantId, string modelAlias, CancellationToken ct = default)
    {
        var snapshot = await GetSnapshotAsync(tenantId, ct).ConfigureAwait(false);
        if (snapshot is null)
        {
            return await _fallback.GetAliasChainAsync(tenantId, modelAlias, ct).ConfigureAwait(false);
        }

        return snapshot.Aliases.TryGetValue(modelAlias, out var chain) ? chain : null;
    }

    /// <inheritdoc/>
    public void Invalidate(Guid tenantId)
    {
        Interlocked.Increment(ref _generation);
        _cache.TryRemove(tenantId, out _);
    }

    /// <summary>Returns the cached snapshot of a tenant, loading it when absent or expired; null means the tenant has no rows.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Serve an unexpired cache entry.
    /// 2. Otherwise load the tenant's routes with their entries in one query, enabled entries only, ordered by Ordinal.
    /// 3. Cache the result unless an invalidation happened while loading (the generation changed), so a stale read never outlives a change.
    /// </remarks>
    private async Task<TenantSnapshot?> GetSnapshotAsync(Guid tenantId, CancellationToken ct)
    {
        if (_cache.TryGetValue(tenantId, out var cached) && cached.ExpiresAt > _time.GetUtcNow())
        {
            return cached.Snapshot;
        }

        var generationAtStart = Volatile.Read(ref _generation);
        List<RouteRecord> routes;
        await using (var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            routes = await db.Routes.AsNoTracking().Include(r => r.Entries)
                .Where(r => r.TenantId == tenantId)
                .ToListAsync(ct).ConfigureAwait(false);
        }

        TenantSnapshot? snapshot = null;
        if (routes.Count > 0)
        {
            snapshot = new TenantSnapshot(
                Build(routes, AliasKind),
                Build(routes, HintKind));
        }

        if (Volatile.Read(ref _generation) == generationAtStart)
        {
            _cache[tenantId] = (snapshot, _time.GetUtcNow() + _ttl);
        }

        return snapshot;
    }

    /// <summary>Maps the routes of one kind to key to ordered enabled chain.</summary>
    private static Dictionary<string, IReadOnlyList<RoutingTableEntry>> Build(IEnumerable<RouteRecord> routes, string kind) =>
        routes.Where(r => r.RouteKind == kind).ToDictionary(
            r => r.RouteKey,
            r => (IReadOnlyList<RoutingTableEntry>)r.Entries
                .Where(e => e.Enabled)
                .OrderBy(e => e.Ordinal)
                .Select(e => new RoutingTableEntry(e.ProviderId, e.ModelId, e.ContextWindowTokens, e.InputPricePer1KUsd, e.OutputPricePer1KUsd))
                .ToList(),
            StringComparer.Ordinal);

    /// <summary>One tenant's loaded table.</summary>
    private sealed record TenantSnapshot(
        Dictionary<string, IReadOnlyList<RoutingTableEntry>> Aliases,
        Dictionary<string, IReadOnlyList<RoutingTableEntry>> Hints);
}
