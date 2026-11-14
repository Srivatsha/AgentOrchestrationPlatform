// File: ProviderKeyResolver.cs
// Chooses the provider API key for one call, in this order: the project's own key, then the tenant's
// default key (skipped when the tenant requires project keys, a value the caller supplies), otherwise a ProviderKeyMissing refusal.
// The tenant and project ids are the ones the platform derived for the call (run -> workflow -> project,
// or the chat's workflow), never client values. Results are cached briefly through IProviderKeyCache,
// using the cache generation read before loading so a concurrent replace/delete is never overwritten by a stale read.
// Logs name tenant, project, provider and the opaque key id; never the key.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>The real <see cref="IProviderKeyResolver"/>.</summary>
public sealed class ProviderKeyResolver : IProviderKeyResolver
{
    private readonly IProviderKeySecretReader _reader;
    private readonly IProviderKeyCache _cache;
    private readonly ILogger<ProviderKeyResolver> _logger;

    /// <summary>Creates the resolver.</summary>
    /// <param name="reader">Reads the plaintext key of one exact scope.</param>
    /// <param name="cache">The short-lived resolved-key cache.</param>
    /// <param name="logger">Logs resolution outcomes without key material.</param>
    public ProviderKeyResolver(IProviderKeySecretReader reader, IProviderKeyCache cache, ILogger<ProviderKeyResolver> logger)
    {
        _reader = reader;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Serve an unexpired cached key for (tenant, project, provider), except that a cached tenant-default key is never served while the
    ///    caller's "require project keys" switch is on (another process's cache can still hold it after the switch flipped; it falls through
    ///    to the refusal path and is not re-cached). Otherwise remember the cache generation before reading anything.
    /// 2. With a project id, read that project's own key; if present, cache and return it.
    /// 3. Use the "require project keys" switch the caller passed in (the routing policy read it once for this call; this class never
    ///    reads the setting store, so a flip between two reads cannot hand out a tenant default key); when on, refuse (ProviderKeyMissing, project key required).
    ///    A call with no project id is refused too: it cannot hold a project key, and the switch means every call needs one.
    /// 4. Read the tenant default key; if present, cache and return it, otherwise refuse (ProviderKeyMissing).
    /// </remarks>
    public async Task<ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, bool requireProjectKeys, CancellationToken ct)
    {
        var cached = _cache.TryGet(tenantId, projectId, providerId);
        if (cached is not null && !(requireProjectKeys && cached.Scope != ProviderKeyScopeKind.Project))
        {
            return cached;
        }

        var generationAtStart = _cache.Generation;
        if (projectId is { } project)
        {
            var projectCredential = await _reader.ReadAsync(new ProviderKeyScope(tenantId, project), providerId, ct).ConfigureAwait(false);
            if (projectCredential is not null)
            {
                return Cache(tenantId, projectId, providerId, new ResolvedProviderKey(projectCredential, ProviderKeyScopeKind.Project), generationAtStart);
            }
        }

        if (requireProjectKeys)
        {
            _logger.LogWarning(
                "Provider key refused: tenant {TenantId}, project {ProjectId}, provider {ProviderId} has no project key and the tenant requires project keys.",
                tenantId, projectId, providerId);
            throw new ProviderKeyMissingException(providerId, projectKeyRequired: true);
        }

        var tenantCredential = await _reader.ReadAsync(new ProviderKeyScope(tenantId, null), providerId, ct).ConfigureAwait(false);
        if (tenantCredential is null)
        {
            _logger.LogWarning(
                "Provider key missing: tenant {TenantId}, project {ProjectId}, provider {ProviderId} has neither a project key nor a tenant default.",
                tenantId, projectId, providerId);
            throw new ProviderKeyMissingException(providerId, projectKeyRequired: false);
        }

        return Cache(tenantId, projectId, providerId, new ResolvedProviderKey(tenantCredential, ProviderKeyScopeKind.TenantDefault), generationAtStart);
    }

    /// <summary>Stores a resolution in the cache (unless an invalidation happened while it was loading) and returns it.</summary>
    private ResolvedProviderKey Cache(Guid tenantId, Guid? projectId, string providerId, ResolvedProviderKey key, long generationAtStart)
    {
        if (!_cache.Set(tenantId, projectId, providerId, key, generationAtStart))
        {
            _logger.LogDebug("Provider key not cached: tenant {TenantId}, provider {ProviderId} was invalidated while resolving.", tenantId, providerId);
            return key;
        }

        _logger.LogDebug(
            "Provider key resolved: tenant {TenantId}, project {ProjectId}, provider {ProviderId}, key {ProviderKeyId}, scope {Scope}.",
            tenantId, projectId, providerId, key.ProviderKeyId, key.Scope);
        return key;
    }
}
