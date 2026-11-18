// File: SqlProviderKeyStore.cs
// The provider-key store: the single class that writes llm.TenantProviderKeys / llm.ProjectProviderKeys and
// the only one that turns a stored row back into plaintext. It implements two SEPARATE Application ports:
// IProviderKeyStore (set, delete, describe; no plaintext out) for the admin service, and
// IProviderKeySecretReader (plaintext) for the key resolver on the LLM call path.
//
// Storage choice per write: Vault when configured (the secret goes to Vault, the row keeps only metadata and
// the VaultPath), otherwise AES-256-GCM with the configured key-encryption key (the row keeps ciphertext,
// nonce, tag and the KEK id). With neither, a write is refused (ProviderKeyStorageNotConfiguredException);
// there is NO plaintext fallback. The row's ProviderKeyId stays the same while a slot exists (a replace
// re-encrypts with a fresh nonce); deleting and re-creating the slot mints a new id.
//
// Associated data binds (ProviderKeyId, TenantId, ProjectId or empty, ProviderId) rebuilt on read from the
// ROW'S OWN columns, so a row whose scope columns were altered, or ciphertext copied into another row,
// fails authentication. Every query filters by explicit TenantId (and ProjectId for a project slot).

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Domain.Keys;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Security;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Vault-or-encrypted storage of provider keys over the llm schema.</summary>
public sealed class SqlProviderKeyStore : IProviderKeyStore, IProviderKeySecretReader
{
    private const string VaultKind = "Vault";
    private const string EncryptedKind = "Encrypted";

    private readonly IDbContextFactory<LlmSettingsDbContext> _factory;
    private readonly AesGcmProviderKeyCipher? _cipher;
    private readonly IProviderKeyVault? _vault;
    private readonly TimeProvider _time;
    private readonly ILogger<SqlProviderKeyStore> _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="factory">Creates short-lived contexts over the llm schema.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Logs failures without key material.</param>
    /// <param name="cipher">The AES-GCM cipher, or null when no key-encryption key is configured (DI supplies null when unregistered).</param>
    /// <param name="vault">The Vault client, or null when Vault is not configured (DI supplies null when unregistered).</param>
    public SqlProviderKeyStore(
        IDbContextFactory<LlmSettingsDbContext> factory,
        TimeProvider time,
        ILogger<SqlProviderKeyStore> logger,
        AesGcmProviderKeyCipher? cipher = null,
        IProviderKeyVault? vault = null)
    {
        _factory = factory;
        _cipher = cipher;
        _vault = vault;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool IsStorageConfigured => _vault is not null || _cipher is not null;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when neither Vault nor a key-encryption key is configured.
    /// 2. For a project slot, confirm the project belongs to the tenant (defence in depth; the controller already validated it).
    /// 3. Find the slot's row, or create one with a new ProviderKeyId. An existing Vault row on a host without Vault is
    ///    refused (KeyStorageNotConfigured) before anything changes: replacing it would orphan the Vault secret.
    /// 4. Store the secret: Vault (path on the row) or AES-GCM ciphertext with fresh nonce and associated data.
    /// 5. Save; if a concurrent writer created the same slot first (unique violation), reload and update once.
    /// 6. Only AFTER the row is committed, delete the previous Vault secret when it sat at a different path (the prefix changed),
    ///    after a structural check of that path; a failure there is logged and the replace still succeeds (never delete before commit).
    /// </remarks>
    public async Task<ProviderKeyMetadata> SaveAsync(ProviderKeyScope scope, string providerId, string apiKey, Guid actorUserId, CancellationToken ct)
    {
        if (_vault is null && _cipher is null)
        {
            throw new ProviderKeyStorageNotConfiguredException();
        }

        for (var attempt = 1; ; attempt++)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            if (scope.ProjectId is { } projectId)
            {
                var inTenant = await db.Database
                    .SqlQuery<int>($"SELECT COUNT(1) AS [Value] FROM projects.Projects WHERE ProjectId = {projectId} AND TenantId = {scope.TenantId}")
                    .SingleAsync(ct).ConfigureAwait(false);
                if (inTenant == 0)
                {
                    throw new InvalidOperationException("The project does not belong to the tenant.");
                }
            }

            var row = await FindRowAsync(db, scope, providerId, tracking: true, ct).ConfigureAwait(false);
            if (row is null)
            {
                var newId = Guid.NewGuid();
                if (scope.ProjectId is { } pid)
                {
                    var projectRow = new ProjectProviderKeyRecord { ProviderKeyId = newId, TenantId = scope.TenantId, ProjectId = pid, ProviderId = providerId };
                    db.ProjectProviderKeys.Add(projectRow);
                    row = projectRow;
                }
                else
                {
                    var tenantRow = new TenantProviderKeyRecord { ProviderKeyId = newId, TenantId = scope.TenantId, ProviderId = providerId };
                    db.TenantProviderKeys.Add(tenantRow);
                    row = tenantRow;
                }
            }

            string? previousVaultPath = null;
            if (db.Entry(row).State != EntityState.Added && row.StorageKind == VaultKind)
            {
                if (_vault is null)
                {
                    throw ProviderKeyStorageNotConfiguredException.ForVaultReplace();
                }

                previousVaultPath = row.VaultPath;
            }

            await ApplySecretAsync(row, scope, providerId, apiKey, ct).ConfigureAwait(false);
            row.Last4 = ProviderKeyValidator.Last4(apiKey);
            row.UpdatedAt = _time.GetUtcNow().UtcDateTime;
            row.UpdatedByUserId = actorUserId;

            try
            {
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                var metadata = ToMetadata(row);
                await DeleteReplacedVaultSecretAsync(row, previousVaultPath, ct).ConfigureAwait(false);
                return metadata;
            }
            catch (DbUpdateException ex) when (attempt == 1 && ex.InnerException is SqlException { Number: 2627 or 2601 })
            {
                _logger.LogDebug("Provider key slot was created concurrently for tenant {TenantId}; retrying as an update.", scope.TenantId);
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the slot's row; none means nothing to delete.
    /// 2. When the row says Vault and Vault is not configured on this host, refuse (KeyStorageNotConfigured category) so the
    ///    secret is never orphaned; otherwise delete the Vault secret first (a Vault failure aborts, so no orphan secret is left unreferenced).
    /// 3. Remove the row.
    /// </remarks>
    public async Task<bool> DeleteAsync(ProviderKeyScope scope, string providerId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = await FindRowAsync(db, scope, providerId, tracking: true, ct).ConfigureAwait(false);
        if (row is null)
        {
            return false;
        }

        if (row.StorageKind == VaultKind)
        {
            if (_vault is null)
            {
                throw ProviderKeyStorageNotConfiguredException.ForVaultDelete();
            }

            await _vault.DeleteAsync(ExpectedVaultPath(row), ct).ConfigureAwait(false);
        }

        db.Remove(row);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task<ProviderKeyMetadata?> GetMetadataAsync(ProviderKeyScope scope, string providerId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = await FindRowAsync(db, scope, providerId, tracking: false, ct).ConfigureAwait(false);
        return row is null ? null : ToMetadata(row);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ProviderKeyMetadata>> ListAsync(ProviderKeyScope scope, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var rows = scope.ProjectId is { } projectId
            ? (await db.ProjectProviderKeys.AsNoTracking().Where(k => k.TenantId == scope.TenantId && k.ProjectId == projectId).ToListAsync(ct).ConfigureAwait(false)).Cast<ProviderKeyRecordBase>().ToList()
            : (await db.TenantProviderKeys.AsNoTracking().Where(k => k.TenantId == scope.TenantId).ToListAsync(ct).ConfigureAwait(false)).Cast<ProviderKeyRecordBase>().ToList();
        return rows.Select(ToMetadata).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the row of exactly this scope (no fallback between scopes).
    /// 2. Vault rows: rebuild the path from the row's own tenant, project and provider, refuse when the stored path differs
    ///    (no fallback), then read the secret. Encrypted rows: rebuild the associated data from the
    ///    row's own columns and decrypt; a mismatch raises ProviderKeyDecryptionException.
    /// 3. Wrap the plaintext with the row's opaque key id.
    /// </remarks>
    public async Task<ProviderCredential?> ReadAsync(ProviderKeyScope scope, string providerId, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var row = await FindRowAsync(db, scope, providerId, tracking: false, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        string? apiKey;
        if (row.StorageKind == VaultKind)
        {
            if (_vault is null || row.VaultPath is null)
            {
                throw new InvalidOperationException("A provider key is stored in Vault but Vault is not configured on this host.");
            }

            apiKey = await _vault.ReadAsync(ExpectedVaultPath(row), ct).ConfigureAwait(false);
            if (apiKey is null)
            {
                // The slot exists but its secret is gone: an error, never "no key", or the resolver would fall back to the
                // tenant default key (a silent downgrade of the key's scope).
                _logger.LogError("A provider key row exists but Vault has no secret for it; refusing the call (ProviderKeyId {ProviderKeyId}).", row.ProviderKeyId);
                throw new ProviderKeySecretMissingException();
            }
        }
        else
        {
            if (_cipher is null || row.Ciphertext is null || row.Nonce is null || row.Tag is null || row.KekId is null)
            {
                throw new InvalidOperationException("A provider key is stored encrypted but no key-encryption key is configured on this host.");
            }

            var projectId = row is ProjectProviderKeyRecord projectRow ? projectRow.ProjectId : (Guid?)null;
            var aad = ProviderKeyAssociatedData.Build(row.ProviderKeyId, row.TenantId, projectId, row.ProviderId);
            apiKey = _cipher.Decrypt(row.Ciphertext, row.Nonce, row.Tag, row.KekId, aad);
        }

        return apiKey is null ? null : new ProviderCredential(row.ProviderKeyId, apiKey);
    }

    /// <summary>Deletes the Vault secret a replace left behind at the row's previous path, after the new row is committed.</summary>
    /// <param name="row">The committed row (its current VaultPath is the new location).</param>
    /// <param name="previousVaultPath">The path the row held before the replace, or null when it was not a Vault row.</param>
    /// <param name="ct">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Nothing to do when there was no previous Vault path or it equals the new one (the write already replaced it in place).
    /// 2. Refuse (log Warning, do not delete) a previous path that fails the structural check against the row's own tenant, project and provider
    ///    or is not under the configured current or previous Vault prefix (so a tampered row cannot target another mount).
    /// 3. Delete it; any failure is logged at Warning with the ProviderKeyId only and swallowed, because the replace is already committed.
    /// </remarks>
    private async Task DeleteReplacedVaultSecretAsync(ProviderKeyRecordBase row, string? previousVaultPath, CancellationToken ct)
    {
        if (previousVaultPath is null || _vault is null || string.Equals(previousVaultPath, row.VaultPath, StringComparison.Ordinal))
        {
            return;
        }

        var projectId = row is ProjectProviderKeyRecord projectRow ? projectRow.ProjectId : (Guid?)null;
        if (!VaultPathGuard.IsSafeToDelete(previousVaultPath, row.TenantId, projectId, row.ProviderId, _vault.DeletablePathPrefixes))
        {
            _logger.LogWarning("The previous Vault path of a replaced provider key failed the structural check; not deleting it (ProviderKeyId {ProviderKeyId}).", row.ProviderKeyId);
            return;
        }

        try
        {
            await _vault.DeleteAsync(previousVaultPath, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The old Vault secret of a replaced provider key could not be deleted and is orphaned at its previous path {VaultPath} (ProviderKeyId {ProviderKeyId}).", previousVaultPath, row.ProviderKeyId);
        }
    }

    /// <summary>Rebuilds the Vault path a row must have and refuses a stored path that differs.</summary>
    /// <param name="row">A Vault row.</param>
    /// <returns>The verified path.</returns>
    /// <exception cref="InvalidOperationException">The stored path is not the one derived from the row's own columns (value-free message).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Derive the path from the row's TenantId, ProjectId (or default) and ProviderId, never from the stored path.
    /// 2. Compare it with the stored path ordinally; a mismatch means the row was altered or copied, so fail closed.
    /// </remarks>
    private string ExpectedVaultPath(ProviderKeyRecordBase row)
    {
        var projectId = row is ProjectProviderKeyRecord projectRow ? projectRow.ProjectId : (Guid?)null;
        var expected = _vault!.BuildPath(row.TenantId, projectId, row.ProviderId);
        if (!string.Equals(expected, row.VaultPath, StringComparison.Ordinal))
        {
            _logger.LogError("A provider key row's Vault path does not match its tenant, project and provider; refusing to use it (ProviderKeyId {ProviderKeyId}).", row.ProviderKeyId);
            throw new InvalidOperationException("The stored Vault path does not match the key's own scope; refusing to use it.");
        }

        return expected;
    }

    /// <summary>Loads the row of exactly one slot.</summary>
    private static async Task<ProviderKeyRecordBase?> FindRowAsync(LlmSettingsDbContext db, ProviderKeyScope scope, string providerId, bool tracking, CancellationToken ct)
    {
        if (scope.ProjectId is { } projectId)
        {
            var query = db.ProjectProviderKeys.Where(k => k.TenantId == scope.TenantId && k.ProjectId == projectId && k.ProviderId == providerId);
            return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        }

        var tenantQuery = db.TenantProviderKeys.Where(k => k.TenantId == scope.TenantId && k.ProviderId == providerId);
        return await (tracking ? tenantQuery : tenantQuery.AsNoTracking()).SingleOrDefaultAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Puts the secret in Vault or encrypts it, and sets the row's storage columns to match.</summary>
    private async Task ApplySecretAsync(ProviderKeyRecordBase row, ProviderKeyScope scope, string providerId, string apiKey, CancellationToken ct)
    {
        if (_vault is not null)
        {
            var path = _vault.BuildPath(scope.TenantId, scope.ProjectId, providerId);
            await _vault.WriteAsync(path, apiKey, ct).ConfigureAwait(false);
            row.StorageKind = VaultKind;
            row.VaultPath = path;
            row.Ciphertext = null;
            row.Nonce = null;
            row.Tag = null;
            row.KekId = null;
            return;
        }

        var aad = ProviderKeyAssociatedData.Build(row.ProviderKeyId, scope.TenantId, scope.ProjectId, providerId);
        var encrypted = _cipher!.Encrypt(apiKey, aad);
        row.StorageKind = EncryptedKind;
        row.VaultPath = null;
        row.Ciphertext = encrypted.Ciphertext;
        row.Nonce = encrypted.Nonce;
        row.Tag = encrypted.Tag;
        row.KekId = encrypted.KekId;
    }

    /// <summary>Maps a row to its display-safe metadata.</summary>
    private static ProviderKeyMetadata ToMetadata(ProviderKeyRecordBase row) =>
        new(row.ProviderId, true, row.Last4, DateTime.SpecifyKind(row.UpdatedAt, DateTimeKind.Utc), row.UpdatedByUserId, row.StorageKind, row.ProviderKeyId);
}
