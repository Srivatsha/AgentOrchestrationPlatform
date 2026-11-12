// File: ProviderKeyAdminService.cs
// The write-only admin service for provider keys. It validates input (Domain's ProviderKeyValidator),
// hands the plaintext to IProviderKeyStore exactly once, clears this process's cached keys for the
// affected tenant and provider, and returns metadata only. It logs tenant, project, provider, key id and
// actor on every change and never logs or returns the key. Who may call it is decided by the controller.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Domain.Keys;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>The real <see cref="IProviderKeyAdminService"/>.</summary>
public sealed class ProviderKeyAdminService : IProviderKeyAdminService
{
    private readonly IProviderKeyStore _store;
    private readonly IProviderKeyCache _cache;
    private readonly ILogger<ProviderKeyAdminService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Encrypts or vaults and persists the key.</param>
    /// <param name="cache">Cleared after a change so this process stops serving the old key.</param>
    /// <param name="logger">Logs key events without key material.</param>
    public ProviderKeyAdminService(IProviderKeyStore store, IProviderKeyCache cache, ILogger<ProviderKeyAdminService> logger)
    {
        _store = store;
        _cache = cache;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool IsStorageConfigured => _store.IsStorageConfigured;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the provider id and the key (value-free errors).
    /// 2. Store it (encrypt or Vault); a deployment with no secure storage refuses.
    /// 3. Clear cached keys of that tenant and provider, so project entries that fell back to the tenant default refresh too.
    /// 4. Log the event with ids only and return metadata.
    /// </remarks>
    public async Task<ProviderKeyMetadata> SetAsync(ProviderKeyScope scope, string providerId, string apiKey, Guid actorUserId, CancellationToken ct)
    {
        ProviderKeyValidator.Validate(providerId, apiKey);

        var metadata = await _store.SaveAsync(scope, providerId, apiKey, actorUserId, ct).ConfigureAwait(false);
        _cache.Invalidate(scope.TenantId, providerId);

        _logger.LogInformation(
            "Provider key set: tenant {TenantId}, project {ProjectId}, provider {ProviderId}, key {ProviderKeyId}, storage {StorageKind}, actor {ActorUserId}.",
            scope.TenantId, scope.ProjectId, providerId, metadata.ProviderKeyId, metadata.StorageKind, actorUserId);
        return metadata;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate the provider id.
    /// 2. Delete the stored key.
    /// 3. Clear cached keys of that tenant and provider and log the event.
    /// </remarks>
    public async Task<bool> DeleteAsync(ProviderKeyScope scope, string providerId, Guid actorUserId, CancellationToken ct)
    {
        EnsureKnownProvider(providerId);

        var deleted = await _store.DeleteAsync(scope, providerId, ct).ConfigureAwait(false);
        _cache.Invalidate(scope.TenantId, providerId);

        _logger.LogInformation(
            "Provider key deleted: tenant {TenantId}, project {ProjectId}, provider {ProviderId}, existed {Existed}, actor {ActorUserId}.",
            scope.TenantId, scope.ProjectId, providerId, deleted, actorUserId);
        return deleted;
    }

    /// <inheritdoc/>
    public async Task<ProviderKeyMetadata> GetMetadataAsync(ProviderKeyScope scope, string providerId, CancellationToken ct)
    {
        EnsureKnownProvider(providerId);
        return await _store.GetMetadataAsync(scope, providerId, ct).ConfigureAwait(false) ?? ProviderKeyMetadata.NotSet(providerId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the stored slots of the scope.
    /// 2. Return one entry per key-using provider, filling "not set" for providers with no stored key.
    /// </remarks>
    public async Task<IReadOnlyList<ProviderKeyMetadata>> ListAsync(ProviderKeyScope scope, CancellationToken ct)
    {
        var stored = (await _store.ListAsync(scope, ct).ConfigureAwait(false)).ToDictionary(m => m.ProviderId);
        return LlmProviders.All
            .Where(LlmProviders.RequiresApiKey)
            .Select(id => stored.TryGetValue(id, out var metadata) ? metadata : ProviderKeyMetadata.NotSet(id))
            .ToList();
    }

    /// <summary>Rejects an id that is not a known provider.</summary>
    private static void EnsureKnownProvider(string providerId)
    {
        if (!LlmProviders.IsKnown(providerId))
        {
            throw new InvalidProviderKeyException("The provider id is not a known provider.");
        }
    }
}
