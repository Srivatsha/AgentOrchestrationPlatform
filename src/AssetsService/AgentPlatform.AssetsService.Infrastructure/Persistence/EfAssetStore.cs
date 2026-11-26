// File: EfAssetStore.cs
// The concrete IAssetStore. Every query below runs through AssetsDbContext.Assets - the
// ambient-tenant-filtered DbSet - never IgnoreQueryFilters(), so a (projectId, name) pair never
// resolves to a different tenant's row; this mirrors build-projects-service's EfProjectReader.cs
// precedent for the identical "zero special-case code" cross-tenant guarantee.
//
// UPSERT STRATEGY. assets.Assets has no native SQL Server MERGE wrapper in this codebase yet, and
// this is an admin-surface write path (Console's assets module), not a hot concurrent one - so a
// straightforward find-then-branch (update if found, insert if not) is used, exactly like
// build-projects-service's EfProjectStore.InsertAsync relies on the real UNIQUE constraint as the
// backstop rather than a check-then-insert race guard. The one real race window (two concurrent
// callers upserting the SAME brand-new (TenantId, ProjectId, Name) key) is closed by catching the
// UQ_Assets_Tenant_Project_Name violation on the losing INSERT and retrying it as an UPDATE against
// the row the winner just created - never silently dropping the losing caller's write.
//
// CREATE-ONLY (2026-11-07, G11): a createOnly write skips the find and INSERTs; the unique constraint
// decides atomically and a violation surfaces as AssetAlreadyExistsException (never an overwrite).
//
// SECRET ASSETS (2026-11-11, build-asset-secrets): IsSecret is stored with the row and is true only for Text.
// A write that carries a value replaces the stored one without ever reading it; a write that omits the
// value keeps it (secret staying secret), and turning the flag off needs a new value in the same write.
//
// CREDENTIAL KIND AND PROJECT LINKS (2026-11-26, build-project-connections D5, D7, SE-P10): a Credential row carries an optional kind (UsernamePassword, Microsoft365App, ApiCredential; null =
// not stated; null on every other type, a CHECK says so). A write that would change the pair, the kind or the type of a Credential row, or delete it, runs in a transaction that first reads the
// LIVE project links' Pending and Approved revisions on the row WITH UPDLOCK, HOLDLOCK; any hit is CredentialAssetLinkedException (409 CREDENTIAL_ASSET_LINKED with the connection names), because
// the Credential Broker issues the link revision's frozen pair and the screen must never show a different login.
//
// WRITING ONLY THE RELEVANT COLUMN, PER TYPE. Every Upsert* method below sets exactly the one value
// column (or the two credential columns together) matching its own AssetType and explicitly nulls
// every other value column - the same "exactly one slot populated" invariant Domain's Asset
// constructor validates on the read side is maintained here on the write side, so a row can never
// drift into a mixed, ambiguous shape (e.g. both TextValue and IntegerValue populated after a type
// change via re-upsert under a different method).

namespace AgentPlatform.AssetsService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Entities;
using AgentPlatform.AssetsService.Domain.Enums;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;
using AgentPlatform.AssetsService.Infrastructure.Persistence.Records;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>EF Core-backed <see cref="IAssetStore"/>.</summary>
public sealed class EfAssetStore : IAssetStore
{
    /// <summary>SQL Server error numbers for a UNIQUE index/constraint violation - matching
    /// build-projects-service's EfProjectStore.cs precedent for the identical translation.</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    private readonly AssetsDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfAssetStore(AssetsDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query assets.Assets by (ProjectId, Name) through the ambient-tenant-filtered DbSet.
    /// 2. A miss - genuinely nonexistent at this exact scope OR a different tenant's row,
    ///    structurally indistinguishable here - returns null (the caller, AssetReaderService, is
    ///    the one that decides whether to fall back to the tenant-level scope or throw
    ///    AssetNotFoundException).
    /// 3. A hit is reconstructed into the Domain Asset shape, which independently re-validates the
    ///    row's own invariants.
    /// </remarks>
    public async Task<Asset?> FindAsync(Guid? projectId, string name)
    {
        var record = await _db.Assets
            .SingleOrDefaultAsync(a => a.ProjectId == projectId && a.Name == name)
            .ConfigureAwait(false);

        return record is null ? null : ToAsset(record);
    }

    /// <inheritdoc />
    public Task UpsertTextAsync(Guid? projectId, string name, string value, DateTimeOffset now, bool createOnly = false) =>
        UpsertTextAsync(projectId, name, value, isSecret: false, now, createOnly);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the stored row (none for create-only). The effective flag is the request's when given, otherwise the stored
    ///    Text row's current flag (a missing flag keeps it; a new row is not secret). Only an explicit false turns it off.
    /// 2. A write that carries a value is a plain upsert with the effective flag (the value replaces the old one; the old
    ///    value is never read), but a value written while the effective flag is on must be at least 8 characters.
    /// 3. A write with no value never returns anything, and: secret row staying secret keeps its value (only UpdatedAt moves);
    ///    secret row explicitly turned off throws (the flag cannot reveal the old value); non-secret Text row turned on keeps its
    ///    value and becomes secret, but only when the stored value is at least 8 characters (checked here, on the server,
    ///    without returning it); a non-secret write with no value keeps the historical empty-string behaviour;
    ///    any other secret write without a value throws.
    /// </remarks>
    public async Task UpsertTextAsync(Guid? projectId, string name, string? value, bool? isSecret, DateTimeOffset now, bool createOnly = false)
    {
        var existing = createOnly ? null : await _db.Assets
            .SingleOrDefaultAsync(a => a.ProjectId == projectId && a.Name == name)
            .ConfigureAwait(false);

        var existingIsText = existing is not null && existing.AssetTypeId == AssetType.Text.ToTypeId();
        var effectiveSecret = isSecret ?? (existing is not null && existingIsText && existing.IsSecret);

        if (value is not null)
        {
            if (effectiveSecret && !SecretAssetRules.IsLongEnough(value))
            {
                throw new AssetInvalidInputException(SecretAssetRules.TooShortMessage);
            }

            await UpsertAsync(projectId, name, AssetType.Text, textValue: value, integerValue: null, boolValue: null, jsonValue: null, credentialTargetType: null, credentialScopeName: null, now, createOnly, effectiveSecret).ConfigureAwait(false);
            return;
        }

        if (existing is not null && existing.IsSecret && effectiveSecret && existingIsText)
        {
            existing.UpdatedAt = now.UtcDateTime;
            await _db.SaveChangesAsync().ConfigureAwait(false);
            return;
        }

        if (existing is not null && existing.IsSecret && isSecret == false)
        {
            throw new AssetInvalidInputException("A secret asset needs a new value before it can stop being secret.");
        }

        if (effectiveSecret)
        {
            if (existing is not null && existingIsText)
            {
                if (!SecretAssetRules.IsLongEnough(existing.TextValue))
                {
                    throw new AssetInvalidInputException(SecretAssetRules.TooShortMessage);
                }

                existing.IsSecret = true;
                existing.UpdatedAt = now.UtcDateTime;
                await _db.SaveChangesAsync().ConfigureAwait(false);
                return;
            }

            throw new AssetInvalidInputException("A secret asset needs a value.");
        }

        await UpsertAsync(projectId, name, AssetType.Text, textValue: string.Empty, integerValue: null, boolValue: null, jsonValue: null, credentialTargetType: null, credentialScopeName: null, now, createOnly, isSecret: false).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task UpsertIntegerAsync(Guid? projectId, string name, long value, DateTimeOffset now, bool createOnly = false) =>
        UpsertAsync(projectId, name, AssetType.Integer, textValue: null, integerValue: value, boolValue: null, jsonValue: null, credentialTargetType: null, credentialScopeName: null, now, createOnly);

    /// <inheritdoc />
    public Task UpsertBoolAsync(Guid? projectId, string name, bool value, DateTimeOffset now, bool createOnly = false) =>
        UpsertAsync(projectId, name, AssetType.Bool, textValue: null, integerValue: null, boolValue: value, jsonValue: null, credentialTargetType: null, credentialScopeName: null, now, createOnly);

    /// <inheritdoc />
    public Task UpsertJsonAsync(Guid? projectId, string name, string jsonValue, DateTimeOffset now, bool createOnly = false) =>
        UpsertAsync(projectId, name, AssetType.Json, textValue: null, integerValue: null, boolValue: null, jsonValue: jsonValue, credentialTargetType: null, credentialScopeName: null, now, createOnly);

    /// <inheritdoc />
    public Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, DateTimeOffset now, bool createOnly = false) =>
        UpsertAsync(projectId, name, AssetType.Credential, textValue: null, integerValue: null, boolValue: null, jsonValue: null, credentialTargetType: targetType, credentialScopeName: scopeName, now, createOnly);

    /// <inheritdoc />
    public Task UpsertCredentialPointerAsync(Guid? projectId, string name, string targetType, string scopeName, string? credentialKind, DateTimeOffset now, bool createOnly = false) =>
        UpsertAsync(projectId, name, AssetType.Credential, textValue: null, integerValue: null, boolValue: null, jsonValue: null, credentialTargetType: targetType, credentialScopeName: scopeName, now, createOnly, credentialKind: credentialKind);

    /// <inheritdoc />
    /// <remarks>
    /// Idempotent: deleting a row that does not exist at this scope is a benign no-op, never an error.
    /// Steps (build-project-connections D7): a Credential row is deleted inside a transaction that first reads the live project links' Pending and Approved revisions on it WITH UPDLOCK, HOLDLOCK
    /// (so no link can start using it between the check and the delete); any hit is CredentialAssetLinkedException with the connection names. A foreign-key violation (a historical revision still
    /// refers to the asset) is the same refusal with no names.
    /// </remarks>
    public async Task DeleteAsync(Guid? projectId, string name)
    {
        var existing = await _db.Assets.AsNoTracking()
            .Where(a => a.ProjectId == projectId && a.Name == name)
            .Select(a => new { a.AssetId, a.AssetTypeId })
            .SingleOrDefaultAsync()
            .ConfigureAwait(false);
        if (existing is null)
        {
            return;
        }

        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);
        if (existing.AssetTypeId == AssetType.Credential.ToTypeId())
        {
            var linked = await LinkedConnectionNamesAsync(existing.AssetId).ConfigureAwait(false);
            if (linked.Count > 0)
            {
                throw new CredentialAssetLinkedException(linked);
            }
        }

        try
        {
            await _db.Assets
                .Where(a => a.ProjectId == projectId && a.Name == name)
                .ExecuteDeleteAsync()
                .ConfigureAwait(false);
            await transaction.CommitAsync().ConfigureAwait(false);
        }
        catch (SqlException ex) when (ex.Number == 547 && ex.Message.Contains("FK_ProjectConnectionLinkRevisions_Asset", StringComparison.Ordinal))
        {
            throw new CredentialAssetLinkedException(Array.Empty<string>());
        }
    }

    /// <summary>Reads, with UPDLOCK and HOLDLOCK, the names of the connections whose LIVE project link has a Pending or Approved revision that names the asset (D7, SE-P10).</summary>
    /// <param name="assetId">The Credential asset.</param>
    /// <returns>The distinct connection names (empty when no live link uses the asset).</returns>
    /// <remarks>Steps: one parameterised statement on the ambient tenant, run inside the caller's transaction; the lock keeps a concurrent link request from naming the asset until the write commits.</remarks>
    private async Task<IReadOnlyList<string>> LinkedConnectionNamesAsync(Guid assetId)
    {
        var tenant = _db.TenantContextAccessor.Current.Value;
        return await _db.Database.SqlQuery<string>(
            $@"SELECT DISTINCT c.Name AS [Value]
               FROM connectors.ProjectConnectionLinkRevisions r WITH (UPDLOCK, HOLDLOCK)
               INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId AND l.RemovedAt IS NULL
               INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId AND c.TenantId = l.TenantId
               WHERE r.TenantId = {tenant} AND r.CredentialAssetId = {assetId} AND r.Status IN (N'Pending', N'Approved')")
            .ToListAsync()
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Finds the row at the given scope and updates its value columns, or inserts a brand-new row
    /// if none exists - see this file's header for the race-handling fallback.
    /// </summary>
    private async Task UpsertAsync(
        Guid? projectId,
        string name,
        AssetType type,
        string? textValue,
        long? integerValue,
        bool? boolValue,
        string? jsonValue,
        string? credentialTargetType,
        string? credentialScopeName,
        DateTimeOffset now,
        bool createOnly,
        bool isSecret = false,
        string? credentialKind = null)
    {
        // Create-only: no read-then-write. A plain INSERT; the unique constraint is the arbiter.
        var existing = createOnly ? null : await _db.Assets
            .SingleOrDefaultAsync(a => a.ProjectId == projectId && a.Name == name)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            // build-project-connections D7 / SE-P10: an existing Credential row that a live project link uses may not change pair, kind or type. The check runs in the write's transaction
            // with UPDLOCK on the link revisions, and covers an upsert under the same name that would turn the row into another type or point it at another pair.
            var wasCredential = existing.AssetTypeId == AssetType.Credential.ToTypeId();
            var newKind = type == AssetType.Credential ? EffectiveKind(existing, credentialKind) : null;
            var changes = wasCredential
                && (type != AssetType.Credential
                    || !string.Equals(existing.CredentialTargetType, credentialTargetType, StringComparison.Ordinal)
                    || !string.Equals(existing.CredentialScopeName, credentialScopeName, StringComparison.Ordinal)
                    || !string.Equals(existing.CredentialKind, newKind, StringComparison.Ordinal));
            if (changes)
            {
                await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);
                var linked = await LinkedConnectionNamesAsync(existing.AssetId).ConfigureAwait(false);
                if (linked.Count > 0)
                {
                    throw new CredentialAssetLinkedException(linked);
                }

                ApplyValue(existing, type, textValue, integerValue, boolValue, jsonValue, credentialTargetType, credentialScopeName, now, isSecret, newKind);
                await _db.SaveChangesAsync().ConfigureAwait(false);
                await transaction.CommitAsync().ConfigureAwait(false);
                return;
            }

            ApplyValue(existing, type, textValue, integerValue, boolValue, jsonValue, credentialTargetType, credentialScopeName, now, isSecret, newKind);
            await _db.SaveChangesAsync().ConfigureAwait(false);
            return;
        }

        var tenantId = _db.TenantContextAccessor.Current;
        var record = new AssetRecord
        {
            AssetId = Guid.NewGuid(),
            TenantId = tenantId,
            ProjectId = projectId,
            Name = name,
            CreatedAt = now.UtcDateTime,
        };
        ApplyValue(record, type, textValue, integerValue, boolValue, jsonValue, credentialTargetType, credentialScopeName, now, isSecret, type == AssetType.Credential ? EffectiveKind(null, credentialKind) : null);

        _db.Assets.Add(record);

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            // Lost a race against a concurrent insert of the same (TenantId, ProjectId, Name) key -
            // detach the failed insert and retry once as an update against the row the winner just
            // committed, so this caller's write is never silently dropped.
            _db.Entry(record).State = EntityState.Detached;

            if (createOnly)
            {
                throw new AssetAlreadyExistsException(name, projectId);
            }

            var winner = await _db.Assets
                .SingleAsync(a => a.ProjectId == projectId && a.Name == name)
                .ConfigureAwait(false);
            ApplyValue(winner, type, textValue, integerValue, boolValue, jsonValue, credentialTargetType, credentialScopeName, now, isSecret, type == AssetType.Credential ? EffectiveKind(winner, credentialKind) : null);
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The kind a Credential write leaves on the row: null keeps the stored kind (none for a new row), empty clears it, otherwise the validated kind.</summary>
    /// <param name="existing">The stored row, or null for a new row.</param>
    /// <param name="requested">The requested kind (already validated by the writer service).</param>
    /// <returns>The kind to store, or null for none.</returns>
    private static string? EffectiveKind(AssetRecord? existing, string? requested) =>
        requested is null
            ? (existing is not null && existing.AssetTypeId == AssetType.Credential.ToTypeId() ? existing.CredentialKind : null)
            : requested.Length == 0 ? null : requested;

    /// <summary>Sets exactly the value column(s) matching <paramref name="type"/> on <paramref name="record"/>, explicitly nulling every other value column (the credential kind too, unless the row is a Credential).</summary>
    private static void ApplyValue(
        AssetRecord record,
        AssetType type,
        string? textValue,
        long? integerValue,
        bool? boolValue,
        string? jsonValue,
        string? credentialTargetType,
        string? credentialScopeName,
        DateTimeOffset now,
        bool isSecret = false,
        string? credentialKind = null)
    {
        record.AssetTypeId = type.ToTypeId();
        record.CredentialKind = type == AssetType.Credential ? credentialKind : null;
        record.IsSecret = isSecret && type == AssetType.Text;
        record.TextValue = textValue;
        record.IntegerValue = integerValue;
        record.BoolValue = boolValue;
        record.JsonValue = jsonValue;
        record.CredentialTargetType = credentialTargetType;
        record.CredentialScopeName = credentialScopeName;
        record.UpdatedAt = now.UtcDateTime;
    }

    /// <summary>Maps one EF-mapped <see cref="AssetRecord"/> to its Domain <see cref="Asset"/>, which independently re-validates the row's own shape invariant.</summary>
    private static Asset ToAsset(AssetRecord record) => new(
        new Domain.ValueObjects.AssetId(record.AssetId),
        record.TenantId.Value,
        record.ProjectId,
        record.Name,
        AssetTypeExtensions.ParseTypeId(record.AssetTypeId),
        record.TextValue,
        record.IntegerValue,
        record.BoolValue,
        record.JsonValue,
        record.CredentialTargetType,
        record.CredentialScopeName,
        record.CreatedAt,
        record.UpdatedAt,
        record.IsSecret);
}
