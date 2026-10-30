// File: AssetReaderService.cs
// The concrete IAssetReader. ResolveAsync is the ONE place
// "project-level-overrides-tenant-level" lookup order is implemented - every one of the five
// public methods below calls through it, per this chunk's own Deliverables: "Project-level-
// overrides-tenant-level lookup order is implemented once, inside IAssetReader, not re-derived per
// caller." TenantId is read from the ambient Multi-Tenancy accessor - IAssetReader's fixed §17
// signatures carry no TenantId parameter of their own.
//
// GetCredentialAsync never pre-validates the asset's stored (TargetType, ScopeName) pair against
// any catalog of its own (none exists - component-technical-specification.md §17's 2026-10-02
// correction) - it builds the CredentialScope straight from the resolved Asset and hands the
// request to ICredentialBrokerClient.RequestAsync unconditionally, returning whatever the Broker
// decides (an issued lease, or a thrown CredentialCheckoutDeniedException on a policy Deny) back to
// the caller unchanged.

namespace AgentPlatform.AssetsService.Application.Services;

using System.Text.Json;

using Microsoft.Extensions.Logging;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Domain.Entities;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>The concrete <see cref="IAssetReader"/>.</summary>
public sealed class AssetReaderService : IAssetReader
{
    private readonly IAssetStore _store;
    private readonly ICredentialBrokerClient _brokerClient;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ILogger<AssetReaderService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>assets.Assets</c>.</param>
    /// <param name="brokerClient">This chunk's own HTTP port onto the real Credential Broker.</param>
    /// <param name="tenantContext">Ambient tenant accessor - every lookup's scope.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public AssetReaderService(
        IAssetStore store,
        ICredentialBrokerClient brokerClient,
        ITenantContextAccessor tenantContext,
        ILogger<AssetReaderService> logger)
    {
        _store = store;
        _brokerClient = brokerClient;
        _tenantContext = tenantContext;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<string> GetTextAsync(string name, Guid? projectId) =>
        (await ResolveAsync(name, projectId).ConfigureAwait(false)).AsText();

    /// <inheritdoc />
    public async Task<long> GetIntegerAsync(string name, Guid? projectId) =>
        (await ResolveAsync(name, projectId).ConfigureAwait(false)).AsInteger();

    /// <inheritdoc />
    public async Task<bool> GetBoolAsync(string name, Guid? projectId) =>
        (await ResolveAsync(name, projectId).ConfigureAwait(false)).AsBool();

    /// <inheritdoc />
    public async Task<JsonDocument> GetJsonAsync(string name, Guid? projectId)
    {
        var asset = await ResolveAsync(name, projectId).ConfigureAwait(false);
        return JsonDocument.Parse(asset.AsJson());
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the asset via the same project-overrides-tenant lookup every other getter uses.
    /// 2. Build a CredentialScope from its stored (TargetType, ScopeName) pair - throws
    ///    AssetTypeMismatchException if the resolved asset is not Credential-typed.
    /// 3. Delegate entirely to ICredentialBrokerClient.RequestAsync and return its CredentialLease
    ///    unchanged - no second audit trail is kept here (the Broker's own IAuditLogger is the
    ///    single record), and a policy Deny propagates as CredentialCheckoutDeniedException,
    ///    unmodified.
    /// </remarks>
    public async Task<CredentialLease> GetCredentialAsync(string name, Guid? projectId, Guid runId)
    {
        var asset = await ResolveAsync(name, projectId).ConfigureAwait(false);
        var scope = asset.AsCredentialScope();
        var request = new CredentialLeaseRequest(runId, scope, RequestedTtl: null);

        _logger.LogInformation("Requesting credential lease for asset {AssetName} (run {RunId}, scope {Scope}).", name, runId, scope);
        return await _brokerClient.RequestAsync(request, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves an asset by name, trying the project-level scope first (when supplied) and
    /// falling back to the tenant-level default - the one shared implementation of this lookup
    /// order every public method above calls through.
    /// </summary>
    /// <param name="name">The asset's name.</param>
    /// <param name="projectId">The project-level scope to try first, or <see langword="null"/> to look up the tenant-level default directly.</param>
    /// <exception cref="AssetNotFoundException">Thrown when no row exists at either scope.</exception>
    private async Task<Asset> ResolveAsync(string name, Guid? projectId)
    {
        var tenantId = _tenantContext.Current.Value;

        if (projectId is { } scopedProjectId)
        {
            var projectLevel = await _store.FindAsync(scopedProjectId, name).ConfigureAwait(false);
            if (projectLevel is not null)
            {
                return projectLevel;
            }
        }

        var tenantLevel = await _store.FindAsync(projectId: null, name).ConfigureAwait(false);
        return tenantLevel ?? throw new AssetNotFoundException(tenantId, projectId, name);
    }
}
