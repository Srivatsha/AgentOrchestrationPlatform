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
public sealed class AssetWriterService : IAssetWriter, IAssetCreator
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
    public Task UpsertTextAsync(string name, Guid? projectId, string value) => WriteTextAsync(name, projectId, value, isSecret: false, createOnly: false);

    /// <inheritdoc />
    public Task UpsertTextAsync(string name, Guid? projectId, string? value, bool? isSecret) => WriteTextAsync(name, projectId, value, isSecret, createOnly: false);

    /// <inheritdoc />
    public Task CreateTextAsync(string name, Guid? projectId, string? value, bool? isSecret) => WriteTextAsync(name, projectId, value, isSecret, createOnly: true);

    /// <inheritdoc />
    public Task UpsertIntegerAsync(string name, Guid? projectId, long value) => WriteIntegerAsync(name, projectId, value, createOnly: false);

    /// <inheritdoc />
    public Task UpsertBoolAsync(string name, Guid? projectId, bool value) => WriteBoolAsync(name, projectId, value, createOnly: false);

    /// <inheritdoc />
    public Task UpsertJsonAsync(string name, Guid? projectId, JsonDocument value) => WriteJsonAsync(name, projectId, value, createOnly: false);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold assets.manage in their own ambient tenant.
    /// 1b. Require a non-null ProjectId to resolve in the caller's own tenant.
    /// 2. Validate only the pointer's SHAPE (both parts non-blank) - never a catalog lookup; see this
    ///    file's header. Blank parts throw AssetInvalidInputException (HTTP 400 at the Gateway).
    /// 3. Store the (TargetType, ScopeName) pair only - the secret itself is never a parameter
    ///    anywhere on this interface.
    /// </remarks>
    public Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName) =>
        WriteCredentialAsync(name, projectId, targetType, scopeName, null, createOnly: false);

    /// <inheritdoc />
    public Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName, string? credentialKind) =>
        WriteCredentialAsync(name, projectId, targetType, scopeName, credentialKind, createOnly: false);

    /// <inheritdoc />
    public Task CreateTextAsync(string name, Guid? projectId, string value) => WriteTextAsync(name, projectId, value, isSecret: false, createOnly: true);

    /// <inheritdoc />
    public Task CreateIntegerAsync(string name, Guid? projectId, long value) => WriteIntegerAsync(name, projectId, value, createOnly: true);

    /// <inheritdoc />
    public Task CreateBoolAsync(string name, Guid? projectId, bool value) => WriteBoolAsync(name, projectId, value, createOnly: true);

    /// <inheritdoc />
    public Task CreateJsonAsync(string name, Guid? projectId, JsonDocument value) => WriteJsonAsync(name, projectId, value, createOnly: true);

    /// <inheritdoc />
    public Task CreateCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName) =>
        WriteCredentialAsync(name, projectId, targetType, scopeName, null, createOnly: true);

    /// <inheritdoc />
    public Task CreateCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName, string? credentialKind) =>
        WriteCredentialAsync(name, projectId, targetType, scopeName, credentialKind, createOnly: true);

    /// <summary>Shared Text write (build-asset-secrets: carries the secret flag).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Permission, name check and project check (PrepareAsync).
    /// 2. An explicit secret write whose new value is shorter than the minimum is refused here (400), before the store.
    /// 3. Hand value (nullable) and flag (nullable) to the store, which applies the keep-flag, keep-value, flag-off and
    ///    short-stored-value rules against the stored row.
    /// 4. Log the name, scope and flag only, never the value.
    /// </remarks>
    private async Task WriteTextAsync(string name, Guid? projectId, string? value, bool? isSecret, bool createOnly)
    {
        await PrepareAsync(name, projectId).ConfigureAwait(false);
        if (isSecret == true && value is not null && !SecretAssetRules.IsLongEnough(value))
        {
            throw new AssetInvalidInputException(SecretAssetRules.TooShortMessage);
        }

        await _store.UpsertTextAsync(projectId, name, value, isSecret, _timeProvider.GetUtcNow(), createOnly).ConfigureAwait(false);
        _logger.LogInformation("Text asset {AssetName} written (project {ProjectId}, createOnly {CreateOnly}, secret {IsSecret}).", name, projectId, createOnly, isSecret?.ToString() ?? "unchanged");
    }

    /// <summary>Shared Integer write. Steps: permission, name check, project check, store write, log.</summary>
    private async Task WriteIntegerAsync(string name, Guid? projectId, long value, bool createOnly)
    {
        await PrepareAsync(name, projectId).ConfigureAwait(false);
        await _store.UpsertIntegerAsync(projectId, name, value, _timeProvider.GetUtcNow(), createOnly).ConfigureAwait(false);
        _logger.LogInformation("Integer asset {AssetName} written (project {ProjectId}, createOnly {CreateOnly}).", name, projectId, createOnly);
    }

    /// <summary>Shared Bool write. Steps: permission, name check, project check, store write, log.</summary>
    private async Task WriteBoolAsync(string name, Guid? projectId, bool value, bool createOnly)
    {
        await PrepareAsync(name, projectId).ConfigureAwait(false);
        await _store.UpsertBoolAsync(projectId, name, value, _timeProvider.GetUtcNow(), createOnly).ConfigureAwait(false);
        _logger.LogInformation("Bool asset {AssetName} written (project {ProjectId}, createOnly {CreateOnly}).", name, projectId, createOnly);
    }

    /// <summary>Shared Json write. Steps: permission, name check, project check, store write, log.</summary>
    private async Task WriteJsonAsync(string name, Guid? projectId, JsonDocument value, bool createOnly)
    {
        await PrepareAsync(name, projectId).ConfigureAwait(false);
        var rawJson = value.RootElement.GetRawText();
        await _store.UpsertJsonAsync(projectId, name, rawJson, _timeProvider.GetUtcNow(), createOnly).ConfigureAwait(false);
        _logger.LogInformation("Json asset {AssetName} written (project {ProjectId}, createOnly {CreateOnly}).", name, projectId, createOnly);
    }

    /// <summary>Shared Credential-pointer write. Steps: permission, name check, project check, shape check, kind check, store write, log.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Permission, name check and project check (PrepareAsync).
    /// 2. The pair must be both parts non-blank (the shape check, as before).
    /// 3. The kind (build-project-connections D5): null keeps the stored kind, empty or "NotStated" clears it, UsernamePassword / Microsoft365App / ApiCredential set it, anything else is 400.
    /// 4. The store writes the row (inside its own transaction it refuses, with CredentialAssetLinkedException, a change an approved or pending project link would be hurt by) and the pair, never a secret, is logged.
    /// </remarks>
    private async Task WriteCredentialAsync(string name, Guid? projectId, string targetType, string scopeName, string? credentialKind, bool createOnly)
    {
        await PrepareAsync(name, projectId).ConfigureAwait(false);

        CredentialScope scope;
        try
        {
            scope = new CredentialScope(targetType, scopeName);
        }
        catch (ArgumentException)
        {
            throw new AssetInvalidInputException("A credential asset needs both a target type and a scope name.");
        }

        var kind = NormalizeKind(credentialKind);
        await _store.UpsertCredentialPointerAsync(projectId, name, scope.TargetType, scope.ScopeName, kind, _timeProvider.GetUtcNow(), createOnly).ConfigureAwait(false);
        _logger.LogInformation("Credential pointer asset {AssetName} written (project {ProjectId}, scope {Scope}, kind {Kind}, createOnly {CreateOnly}).", name, projectId, scope, kind ?? "unchanged", createOnly);
    }

    /// <summary>Normalises a requested kind: null stays null (keep), blank or "NotStated" becomes empty (clear), a known kind stays, anything else is refused.</summary>
    /// <param name="kind">The requested kind.</param>
    /// <returns>Null (keep), empty (clear) or the kind.</returns>
    /// <exception cref="AssetInvalidInputException">The kind is not one of the three the platform stores.</exception>
    private static string? NormalizeKind(string? kind)
    {
        if (kind is null)
        {
            return null;
        }

        var trimmed = kind.Trim();
        if (trimmed.Length == 0 || string.Equals(trimmed, "NotStated", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        return trimmed is "UsernamePassword" or "Microsoft365App" or "ApiCredential"
            ? trimmed
            : throw new AssetInvalidInputException("The credential kind must be Username and password, Microsoft 365 app, API credential or not stated.");
    }

    /// <summary>
    /// Common write preamble.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Permission first (an unauthorized caller learns nothing else).
    /// 2. A blank name throws AssetInvalidInputException (HTTP 400).
    /// 3. A non-null ProjectId must resolve in the caller's tenant.
    /// </remarks>
    private async Task PrepareAsync(string? name, Guid? projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new AssetInvalidInputException("An asset name is required.");
        }

        await EnsureProjectValidAsync(projectId).ConfigureAwait(false);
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
