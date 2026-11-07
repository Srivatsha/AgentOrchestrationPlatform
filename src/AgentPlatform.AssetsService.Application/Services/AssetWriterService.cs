// File: AssetWriterService.cs
// The concrete IAssetWriter, enforcing component-technical-specification.md §17's Security
// checklist: "IAssetWriter mutations require assets.manage, checked through IPermissionChecker
// (§18)." Every public method here checks EnsureCallerCanManageAsync() FIRST, before ever touching
// IAssetStore - mirroring build-projects-service's ProjectMembershipService.cs precedent for the
// identical "permission before any store access" discipline.
//
// UpsertCredentialPointerAsync validates ONLY shape (both TargetType/ScopeName non-blank, via the
// same Domain.ValueObjects.CredentialScope constructor GetCredentialAsync itself builds) - never a
// "scope catalog" lookup, per this chunk's own Do-not list: no such catalog exists to validate
// against, and an unauthorized pointer is meant to Deny fail-closed only when GetCredentialAsync
// is actually called for a real run, not at write time.
//
// Tenant guards (2026-11-06, build-tenant-guards): after the permission check, every write that
// carries a non-null ProjectId requires it to resolve in the caller's own tenant through
// IProjectValidator (local port, bridged to the real IProjectReader). A missing and a foreign id
// both throw AssetProjectNotFoundException with an identical message. A null ProjectId is a
// tenant-level asset and stays valid. Permission first, then project, so an unauthorized caller
// learns nothing about project ids.

namespace AgentPlatform.AssetsService.Application.Services;

using System.Text.Json;

using Microsoft.Extensions.Logging;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>The concrete <see cref="IAssetWriter"/>.</summary>
public sealed class AssetWriterService : IAssetWriter
{
    /// <summary>The permission code gating every write - see
    /// data-model-specification.md §4.1's seeded permission-code list.</summary>
    private const string AssetsManagePermissionCode = "assets.manage";

    private readonly IAssetStore _store;
    private readonly IPermissionChecker _permissionChecker;
    private readonly IProjectValidator _projectValidator;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AssetWriterService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>assets.Assets</c>.</param>
    /// <param name="permissionChecker">The platform's authorization seam (see IPermissionChecker.cs's header).</param>
    /// <param name="projectValidator">Local port that confirms a ProjectId belongs to the caller's tenant.</param>
    /// <param name="tenantContext">Ambient tenant accessor - the permission check's target tenant.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public AssetWriterService(
        IAssetStore store,
        IPermissionChecker permissionChecker,
        IProjectValidator projectValidator,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider,
        ILogger<AssetWriterService> logger)
    {
        _store = store;
        _permissionChecker = permissionChecker;
        _projectValidator = projectValidator;
        _tenantContext = tenantContext;
        _callerContext = callerContext;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task UpsertTextAsync(string name, Guid? projectId, string value)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
        await _store.UpsertTextAsync(projectId, name, value, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Text asset {AssetName} upserted (project {ProjectId}).", name, projectId);
    }

    /// <inheritdoc />
    public async Task UpsertIntegerAsync(string name, Guid? projectId, long value)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
        await _store.UpsertIntegerAsync(projectId, name, value, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Integer asset {AssetName} upserted (project {ProjectId}).", name, projectId);
    }

    /// <inheritdoc />
    public async Task UpsertBoolAsync(string name, Guid? projectId, bool value)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
        await _store.UpsertBoolAsync(projectId, name, value, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Bool asset {AssetName} upserted (project {ProjectId}).", name, projectId);
    }

    /// <inheritdoc />
    public async Task UpsertJsonAsync(string name, Guid? projectId, JsonDocument value)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
        var rawJson = value.RootElement.GetRawText();
        await _store.UpsertJsonAsync(projectId, name, rawJson, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Json asset {AssetName} upserted (project {ProjectId}).", name, projectId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold assets.manage in their own ambient tenant.
    /// 1b. Require a non-null ProjectId to resolve in the caller's own tenant.
    /// 2. Validate only the pointer's SHAPE (both parts non-blank) via the same CredentialScope
    ///    constructor GetCredentialAsync itself uses - never a catalog lookup; see this file's
    ///    header.
    /// 3. Store the (TargetType, ScopeName) pair only - the secret itself is never a parameter
    ///    anywhere on this interface.
    /// </remarks>
    public async Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);

        var scope = new CredentialScope(targetType, scopeName);
        await _store.UpsertCredentialPointerAsync(projectId, name, scope.TargetType, scope.ScopeName, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Credential pointer asset {AssetName} upserted (project {ProjectId}, scope {Scope}).", name, projectId, scope);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, Guid? projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
        await _store.DeleteAsync(projectId, name).ConfigureAwait(false);
        _logger.LogInformation("Asset {AssetName} deleted (project {ProjectId}).", name, projectId);
    }

    /// <summary>
    /// Throws <see cref="AssetProjectNotFoundException"/> when a non-null project id does not
    /// resolve in the caller's own tenant.
    /// </summary>
    /// <param name="projectId">The write's project scope; null means tenant level and is always valid.</param>
    /// <remarks>
    /// Steps:
    /// 1. Return immediately for a null ProjectId (tenant-level asset).
    /// 2. Ask IProjectValidator whether the id resolves in the ambient tenant; a missing id and
    ///    another tenant's id are indistinguishable there.
    /// 3. Throw the same fixed-message exception for any miss; archived projects are valid.
    /// </remarks>
    private async Task EnsureProjectValidAsync(Guid? projectId)
    {
        if (projectId.HasValue && !await _projectValidator.ProjectExistsAsync(projectId.Value).ConfigureAwait(false))
        {
            throw new AssetProjectNotFoundException();
        }
    }

    /// <summary>
    /// Throws <see cref="AssetAuthorizationException"/> unless the ambient caller holds
    /// <c>assets.manage</c> in their own ambient tenant.
    /// </summary>
    private async Task EnsureCallerCanManageAsync()
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, AssetsManagePermissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} denied an assets.manage-gated write in tenant {TenantId}.", callerId, tenantId);
            throw new AssetAuthorizationException(tenantId, callerId);
        }
    }
}
