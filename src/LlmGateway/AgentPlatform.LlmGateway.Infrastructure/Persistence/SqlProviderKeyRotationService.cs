// File: SqlProviderKeyRotationService.cs
// Rolling re-encryption of stored provider keys from older key-encryption keys (KEKs) to the active one, and the per-KEK
// row counts the operator and the startup check use. Rotation works ROW BY ROW so the platform stays live: every key in the
// ring still decrypts its own rows while the sweep runs, and a run can be stopped and rerun (rows already on the active key
// are not selected again, so the state at any moment is valid).
//
// Per row: decrypt with the key the row names, using associated data rebuilt from the row's OWN columns exactly as the
// reader does; encrypt the same bytes with the active key, a fresh nonce and the same associated data (see
// AesGcmProviderKeyCipher.Reencrypt, which never makes a string); write with a compare-and-swap
// (WHERE ProviderKeyId, KekId and Nonce still equal what was read). If a concurrent replace changed the row, or it was
// deleted, the swap affects 0 rows and the row is left exactly as it is: a rotation can never overwrite a newer value or
// bring back a deleted row. Vault rows are not touched. Both tables (tenant defaults and project keys) are swept.
// Logs carry counts and KEK ids only; no plaintext is cached.

using System.Security.Cryptography;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Domain.Keys;
using AgentPlatform.LlmGateway.Infrastructure.Security;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>SQL implementation of <see cref="IProviderKeyRotationService"/>.</summary>
public sealed class SqlProviderKeyRotationService : IProviderKeyRotationService
{
    private const string EncryptedKind = "Encrypted";
    private const int BatchSize = 100;

    private readonly IDbContextFactory<LlmSettingsDbContext> _factory;
    private readonly AesGcmProviderKeyCipher? _cipher;
    private readonly ILogger<SqlProviderKeyRotationService> _logger;
    private readonly Func<Guid, CancellationToken, Task>? _beforeWrite;

    /// <summary>Creates the service.</summary>
    /// <param name="factory">Creates short-lived contexts over the llm schema.</param>
    /// <param name="logger">Logs counts and key-encryption key ids only.</param>
    /// <param name="cipher">The key ring cipher, or null when no key-encryption key is configured (rotation then refuses).</param>
    /// <remarks>
    /// Steps:
    /// 1. This is the only public constructor, so dependency injection always picks it; it carries no test seam, so nothing a
    ///    container could resolve (a registered delegate type) can inject a hook into the compare-and-swap path.
    /// 2. It forwards to the internal constructor with no hook.
    /// </remarks>
    public SqlProviderKeyRotationService(
        IDbContextFactory<LlmSettingsDbContext> factory,
        ILogger<SqlProviderKeyRotationService> logger,
        AesGcmProviderKeyCipher? cipher = null)
        : this(factory, logger, cipher, beforeWrite: null)
    {
    }

    /// <summary>Creates the service with a test seam (visible to the test project only, never resolved by dependency injection).</summary>
    /// <param name="factory">Creates short-lived contexts over the llm schema.</param>
    /// <param name="logger">Logs counts and key-encryption key ids only.</param>
    /// <param name="cipher">The key ring cipher, or null.</param>
    /// <param name="beforeWrite">Called with the row's key id after the new ciphertext is computed and before the compare-and-swap; null in production.</param>
    internal SqlProviderKeyRotationService(
        IDbContextFactory<LlmSettingsDbContext> factory,
        ILogger<SqlProviderKeyRotationService> logger,
        AesGcmProviderKeyCipher? cipher,
        Func<Guid, CancellationToken, Task>? beforeWrite)
    {
        _factory = factory;
        _logger = logger;
        _cipher = cipher;
        _beforeWrite = beforeWrite;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Group the Encrypted rows of both tables by KekId and count them.
    /// 2. Merge the two tables' counts by id and mark whether this host holds each key.
    /// </remarks>
    public async Task<IReadOnlyList<ProviderKeyKekCount>> CountByKekAsync(CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var tenantRows = await db.TenantProviderKeys.AsNoTracking().Where(k => k.StorageKind == EncryptedKind)
            .GroupBy(k => k.KekId).Select(g => new { KekId = g.Key, Rows = g.Count() }).ToListAsync(ct).ConfigureAwait(false);
        var projectRows = await db.ProjectProviderKeys.AsNoTracking().Where(k => k.StorageKind == EncryptedKind)
            .GroupBy(k => k.KekId).Select(g => new { KekId = g.Key, Rows = g.Count() }).ToListAsync(ct).ConfigureAwait(false);

        return tenantRows.Concat(projectRows)
            .GroupBy(r => r.KekId ?? string.Empty, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new ProviderKeyKekCount(g.Key, g.Sum(r => r.Rows), _cipher is not null && _cipher.KnownKekIds.Contains(g.Key)))
            .ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when no key-encryption key is configured.
    /// 2. For each table, page through Encrypted rows whose KekId is not the active one, in key-id order (a keyset, so a skipped row is not revisited).
    /// 3. For each row: rotate it (see <see cref="RotateRowAsync"/>); count the outcome; stop between rows on cancellation or when maxRows were rotated.
    /// 4. Count what is left and log counts and key ids only.
    /// </remarks>
    public async Task<ProviderKeyRotationResult> RotateAsync(int? maxRows, CancellationToken ct)
    {
        if (_cipher is null)
        {
            throw new InvalidOperationException("Provider-key rotation needs a key-encryption key to be configured (LlmGateway:ProviderKeys).");
        }

        var active = _cipher.KekId;
        int rotated = 0, skipped = 0, failed = 0;
        var limitReached = false;

        foreach (var projectTable in new[] { false, true })
        {
            var last = Guid.Empty;
            while (!limitReached && !ct.IsCancellationRequested)
            {
                var batch = await LoadBatchAsync(projectTable, active, last, ct).ConfigureAwait(false);
                if (batch.Count == 0)
                {
                    break;
                }

                foreach (var row in batch)
                {
                    if (ct.IsCancellationRequested || (maxRows.HasValue && rotated >= maxRows.Value))
                    {
                        limitReached = true;
                        break;
                    }

                    last = row.ProviderKeyId;
                    switch (await RotateRowAsync(projectTable, row, ct).ConfigureAwait(false))
                    {
                        case RowOutcome.Rotated: rotated++; break;
                        case RowOutcome.Skipped: skipped++; break;
                        default: failed++; break;
                    }
                }
            }
        }

        var remaining = (await CountByKekAsync(CancellationToken.None).ConfigureAwait(false)).Where(c => c.KekId != active).Sum(c => c.Rows);
        _logger.LogInformation(
            "Provider-key rotation finished: {Rotated} rotated, {SkippedConcurrent} skipped (changed meanwhile), {Failed} could not be decrypted, {Remaining} rows remain on a key other than the active key {ActiveKekId}.",
            rotated, skipped, failed, remaining, active);
        return new ProviderKeyRotationResult(active, rotated, skipped, failed, remaining);
    }

    private enum RowOutcome { Rotated, Skipped, Failed }

    /// <summary>The columns of a row that rotation needs.</summary>
    private sealed record RowSnapshot(Guid ProviderKeyId, Guid TenantId, Guid? ProjectId, string ProviderId, byte[] Ciphertext, byte[] Nonce, byte[] Tag, string KekId);

    /// <summary>Loads the next batch of rows not on the active key, after a key id.</summary>
    private async Task<List<RowSnapshot>> LoadBatchAsync(bool projectTable, string active, Guid after, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (projectTable)
        {
            var rows = await db.ProjectProviderKeys.AsNoTracking()
                .Where(k => k.StorageKind == EncryptedKind && k.KekId != active && k.ProviderKeyId.CompareTo(after) > 0)
                .OrderBy(k => k.ProviderKeyId).Take(BatchSize).ToListAsync(ct).ConfigureAwait(false);
            return rows.Where(k => k.Ciphertext is not null && k.Nonce is not null && k.Tag is not null && k.KekId is not null)
                .Select(k => new RowSnapshot(k.ProviderKeyId, k.TenantId, k.ProjectId, k.ProviderId, k.Ciphertext!, k.Nonce!, k.Tag!, k.KekId!)).ToList();
        }

        var tenantRows = await db.TenantProviderKeys.AsNoTracking()
            .Where(k => k.StorageKind == EncryptedKind && k.KekId != active && k.ProviderKeyId.CompareTo(after) > 0)
            .OrderBy(k => k.ProviderKeyId).Take(BatchSize).ToListAsync(ct).ConfigureAwait(false);
        return tenantRows.Where(k => k.Ciphertext is not null && k.Nonce is not null && k.Tag is not null && k.KekId is not null)
            .Select(k => new RowSnapshot(k.ProviderKeyId, k.TenantId, null, k.ProviderId, k.Ciphertext!, k.Nonce!, k.Tag!, k.KekId!)).ToList();
    }

    /// <summary>Re-encrypts one row and writes it with a compare-and-swap.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Rebuild the associated data from the row's own columns (key id, tenant, project or none, provider).
    /// 2. Re-encrypt under the active key with a fresh nonce; a row that cannot be authenticated is counted as failed and left unchanged.
    /// 3. UPDATE ... WHERE the key id, old KekId and old nonce still match and the row is still Encrypted; 0 rows affected means it changed or was deleted, so skip.
    /// </remarks>
    private async Task<RowOutcome> RotateRowAsync(bool projectTable, RowSnapshot row, CancellationToken ct)
    {
        var aad = ProviderKeyAssociatedData.Build(row.ProviderKeyId, row.TenantId, row.ProjectId, row.ProviderId);
        EncryptedProviderKey renewed;
        try
        {
            renewed = _cipher!.Reencrypt(row.Ciphertext, row.Nonce, row.Tag, row.KekId, aad);
        }
        catch (ProviderKeyDecryptionException)
        {
            _logger.LogError("A provider-key row could not be decrypted during rotation and was left unchanged (ProviderKeyId {ProviderKeyId}, KekId {KekId}).", row.ProviderKeyId, row.KekId);
            return RowOutcome.Failed;
        }

        if (_beforeWrite is not null)
        {
            await _beforeWrite(row.ProviderKeyId, ct).ConfigureAwait(false);
        }

        await using var db = await _factory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
        var affected = projectTable
            ? await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE llm.ProjectProviderKeys SET Ciphertext = {renewed.Ciphertext}, Nonce = {renewed.Nonce}, Tag = {renewed.Tag}, KekId = {renewed.KekId} WHERE ProviderKeyId = {row.ProviderKeyId} AND StorageKind = 'Encrypted' AND KekId = {row.KekId} AND Nonce = {row.Nonce}",
                CancellationToken.None).ConfigureAwait(false)
            : await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE llm.TenantProviderKeys SET Ciphertext = {renewed.Ciphertext}, Nonce = {renewed.Nonce}, Tag = {renewed.Tag}, KekId = {renewed.KekId} WHERE ProviderKeyId = {row.ProviderKeyId} AND StorageKind = 'Encrypted' AND KekId = {row.KekId} AND Nonce = {row.Nonce}",
                CancellationToken.None).ConfigureAwait(false);

        CryptographicOperations.ZeroMemory(renewed.Ciphertext);
        return affected == 1 ? RowOutcome.Rotated : RowOutcome.Skipped;
    }
}
