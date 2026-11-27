// File: IAssetStore.cs
// Persistence port for assets.Assets, composed by AssetReaderService/AssetWriterService (the
// concrete IAssetReader/IAssetWriter) - segregated from those two fixed, public §17 contracts the
// same way build-projects-service's IProjectStore is segregated from IProjectService (SRP: this
// component's own write-path persistence details are never coupled to the public read/write
// seams other components and Console depend on).
//
// NO TenantId PARAMETER, DELIBERATELY - mirrors build-projects-service's IProjectStore/
// IProjectMemberStore precedent exactly: AssetsDbContext applies the Multi-Tenancy library's real
// global EF Core query filter to AssetRecord (the one table this component owns, which carries a
// real TenantId column and implements IHasTenant), so every query through this port is already
// scoped to the ambient tenant - passing TenantId again here would be a second, redundant
// filtering mechanism duplicating what the library already enforces. The Application-layer
// services above this port still read TenantId explicitly from ITenantContextAccessor, but only
// for the one cross-cutting purpose that needs it outside this port: the
// IPermissionChecker.HasPermissionAsync(tenantId, userId, code) authorization check.

namespace AgentPlatform.AssetsService.Application.Interfaces;

using AgentPlatform.AssetsService.Domain.Entities;

/// <summary>Persistence for <c>assets.Assets</c>, scoped to the ambient ("current request") tenant.</summary>
/// <remarks>Added 2026-11-07 (build-console-module-fixes, G11): every Upsert* takes a trailing
/// <c>createOnly</c> flag. When true the write is a plain INSERT that must not replace an existing
/// row; a row already at (tenant, project, name) throws <c>AssetAlreadyExistsException</c>, decided
/// atomically by the UQ_Assets_Tenant_Project_Name unique constraint, never by a prior read.</remarks>
public interface IAssetStore
{
    /// <summary>
    /// Looks up a single asset row by (ambient TenantId, <paramref name="projectId"/>, <paramref name="name"/>).
    /// </summary>
    /// <param name="projectId">The project-level scope to look up, or <see langword="null"/> for the tenant-level default row.</param>
    /// <param name="name">The asset's name.</param>
    /// <returns>The matching <see cref="Asset"/>, or <see langword="null"/> if no such row exists at this exact scope.</returns>
    Task<Asset?> FindAsync(Guid? projectId, string name);

    /// <summary>Inserts or updates a <c>Text</c>-typed row at the given scope.</summary>
    Task UpsertTextAsync(Guid? projectId, string name, string value, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates a <c>Text</c>-typed row with the secret flag (build-asset-secrets).
    /// <paramref name="value"/> null keeps the stored value, allowed only for an existing secret row that
    /// stays secret; any other null, and turning the flag off without a value, throw
    /// <c>AssetInvalidInputException</c>. <paramref name="isSecret"/> null means "keep the stored row's flag" (not secret for a new
    /// row); only an explicit false turns it off. A value written while the flag is on (or turning it on) must be at least 8
    /// characters, and turning the flag on without a value needs a stored value of at least 8. The rules are decided against the
    /// stored row inside the write, without returning the value.</summary>
    Task UpsertTextAsync(Guid? projectId, string name, string? value, bool? isSecret, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates an <c>Integer</c>-typed row at the given scope.</summary>
    Task UpsertIntegerAsync(Guid? projectId, string name, long value, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates a <c>Bool</c>-typed row at the given scope.</summary>
    Task UpsertBoolAsync(Guid? projectId, string name, bool value, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates a <c>Json</c>-typed row at the given scope. <paramref name="jsonValue"/> is already-serialized raw JSON text.</summary>
    Task UpsertJsonAsync(Guid? projectId, string name, string jsonValue, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates a <c>Credential</c>-typed row at the given scope - the
    /// (TargetType, ScopeName) pair only, never a secret value.</summary>
    Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, DateTimeOffset now, bool createOnly = false);

    /// <summary>Inserts or updates a <c>Credential</c>-typed row with its kind (build-project-connections D5). <paramref name="credentialKind"/> null keeps the stored kind (none for a new row),
    /// empty clears it, otherwise it is the validated kind. Inside the write's transaction, with UPDLOCK on the project link revisions, a change of pair, kind or type of an asset a live link
    /// uses throws <c>CredentialAssetLinkedException</c> (D7, SE-P10).</summary>
    Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, string? credentialKind, DateTimeOffset now, bool createOnly = false);

    /// <summary>Deletes the row at the given scope, if any. Idempotent: deleting a nonexistent row is a benign no-op. A Credential asset a live project link uses throws <c>CredentialAssetLinkedException</c>.</summary>
    Task DeleteAsync(Guid? projectId, string name);
}
