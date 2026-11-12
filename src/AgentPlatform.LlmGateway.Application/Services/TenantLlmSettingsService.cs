// File: TenantLlmSettingsService.cs
// Admin service for the tenant's LLM settings. Writing the "require project keys" switch also clears this
// process's cached keys for the tenant, because a cached tenant-default key may no longer be allowed.

using AgentPlatform.LlmGateway.Application.Interfaces;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>The real <see cref="ITenantLlmSettingsService"/>.</summary>
public sealed class TenantLlmSettingsService : ITenantLlmSettingsService
{
    private readonly ITenantLlmSettingsStore _store;
    private readonly IProviderKeyCache _cache;
    private readonly ILogger<TenantLlmSettingsService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persists the settings.</param>
    /// <param name="cache">Cleared when the switch changes.</param>
    /// <param name="logger">Logs the change.</param>
    public TenantLlmSettingsService(ITenantLlmSettingsStore store, IProviderKeyCache cache, ILogger<TenantLlmSettingsService> logger)
    {
        _store = store;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc/>
    public Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct) =>
        _store.GetRequireProjectKeysAsync(tenantId, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Persist the new value.
    /// 2. Clear every cached key of the tenant in this process.
    /// 3. Log tenant, value and actor.
    /// </remarks>
    public async Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct)
    {
        await _store.SetRequireProjectKeysAsync(tenantId, requireProjectKeys, actorUserId, ct).ConfigureAwait(false);
        _cache.Invalidate(tenantId, null);
        _logger.LogInformation(
            "Tenant LLM setting changed: tenant {TenantId}, RequireProjectKeys {RequireProjectKeys}, actor {ActorUserId}.",
            tenantId, requireProjectKeys, actorUserId);
    }
}
