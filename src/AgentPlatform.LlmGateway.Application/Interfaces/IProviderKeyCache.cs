// File: IProviderKeyCache.cs
// A short-lived, in-process cache of resolved keys (at most 30 seconds), and the invalidation hook the
// admin side calls on set and delete. Per-process by design: another host sees a change within the TTL.
// A generation counter, bumped by every Invalidate, lets a resolver that read a key BEFORE a concurrent
// replace or delete refuse to cache it afterwards (the same guard as the routing-table cache).

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Caches resolved provider keys per (tenant, project, provider).</summary>
public interface IProviderKeyCache
{
    /// <summary>Returns a cached, unexpired key.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project or null.</param>
    /// <param name="providerId">The provider.</param>
    /// <returns>The cached key, or null.</returns>
    ResolvedProviderKey? TryGet(Guid tenantId, Guid? projectId, string providerId);

    /// <summary>Caches a resolved key.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project or null.</param>
    /// <param name="providerId">The provider.</param>
    /// <param name="key">The resolved key.</param>
    /// <param name="generationAtStart">The <see cref="Generation"/> read before the key was loaded; when an invalidation happened since, the entry is not stored. Null stores unconditionally.</param>
    /// <returns>True when the entry was stored; false when it was dropped because of a concurrent invalidation.</returns>
    bool Set(Guid tenantId, Guid? projectId, string providerId, ResolvedProviderKey key, long? generationAtStart = null);

    /// <summary>Gets the current invalidation generation; read it before loading a key and pass it to <see cref="Set"/>.</summary>
    long Generation { get; }

    /// <summary>Drops every entry of a tenant, optionally only for one provider.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="providerId">The provider, or null for all providers of the tenant.</param>
    void Invalidate(Guid tenantId, string? providerId);
}
