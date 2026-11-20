// File: ArtifactServices.cs
// The application services of the artifact store (build-connector-framework D8): the writer (quotas, row first, encrypt, put,
// commit), the content reader (committed-only, effective expiry, verify then decrypt), the retention purge and the KEK re-wrap.
// They depend only on the ports and the key ring, so every backend and every host composes the same behaviour.

using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Artifacts.Application.Services;

/// <summary>The size limits of the store (C41). Per-tenant bytes come from Artifacts:MaxBytesPerTenant; the others are platform constants a test may lower.</summary>
public sealed class ArtifactLimits
{
    /// <summary>Plaintext bytes per artifact (16 MiB).</summary>
    public long MaxPlaintextBytes { get; set; } = 16L * 1024 * 1024;

    /// <summary>Artifacts per run.</summary>
    public int MaxArtifactsPerRun { get; set; } = 500;

    /// <summary>Plaintext bytes per run (512 MiB).</summary>
    public long MaxBytesPerRun { get; set; } = 512L * 1024 * 1024;

    /// <summary>Plaintext bytes per tenant (10 GiB).</summary>
    public long MaxBytesPerTenant { get; set; } = 10L * 1024 * 1024 * 1024;
}

/// <summary>Writes an encrypted artifact in the order the threat model fixes (C39): quotas, Pending row, encrypt, put, verify size, Committed.</summary>
public sealed class ArtifactWriter : IArtifactWriter
{
    private readonly IArtifactStore _store;
    private readonly IArtifactMetadataStore _metadata;
    private readonly KeyRing _ring;
    private readonly ArtifactLimits _limits;
    private readonly TimeProvider _time;
    private readonly ILogger<ArtifactWriter> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The backend.</param>
    /// <param name="metadata">The metadata store.</param>
    /// <param name="ring">The key ring (a valid active key is guaranteed by startup validation).</param>
    /// <param name="limits">The quotas.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Logger (ids and counts only).</param>
    public ArtifactWriter(IArtifactStore store, IArtifactMetadataStore metadata, KeyRing ring, ArtifactLimits limits, TimeProvider time, ILogger<ArtifactWriter> logger)
    {
        _store = store;
        _metadata = metadata;
        _ring = ring;
        _limits = limits;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse plaintext over the per-artifact limit (ARTIFACT_TOO_LARGE); refuse a type that is not allowed, an intake-only type without an intake owner, or bytes that do not start like their type (ARTIFACT_WRITE_FAILED).
    /// 2. Read the tenant's retention, then check the quotas and insert the Pending row as one step serialised per tenant (ARTIFACT_RUN_QUOTA, ARTIFACT_TENANT_QUOTA; S11) (row first; a crash from here on leaves a Pending row the purge cleans up).
    /// 4. Encrypt (AAD from the row's ids), put the ciphertext under the key built from the row's Guid columns, verify the stored size.
    /// 5. Set Committed with the encryption parameters. Any failure returns ARTIFACT_WRITE_FAILED; the row stays Pending (never readable).
    /// </remarks>
    public async Task<ArtifactWriteResult> WriteAsync(ArtifactWriteRequest request, CancellationToken cancellationToken)
    {
        if (request.Plaintext.LongLength > _limits.MaxPlaintextBytes)
        {
            return new ArtifactWriteResult(null, ArtifactErrorCodes.TooLarge);
        }

        // BE-C38: only the allowed content types, and an image or zip must start like one (nothing renderable is ever stored). EI-C27: the email attachment types
        // (PDF, TIFF, CSV, XLSX) are stored only for an artifact owned by an intake message, as the table CHECK also enforces.
        if (!ArtifactContentTypes.IsAllowed(request.ContentType)
            || (ArtifactContentTypes.IsIntakeOnly(request.ContentType) && request.IntakeMessageId is null)
            || !ArtifactContentTypes.SignatureMatches(request.ContentType, request.Plaintext))
        {
            return new ArtifactWriteResult(null, ArtifactErrorCodes.WriteFailed);
        }

        try
        {
            var retention = await _metadata.GetRetentionDaysAsync(request.TenantId, cancellationToken).ConfigureAwait(false);
            var artifactId = Guid.NewGuid();
            // build-email-intake Q1: an email attachment is owned by its intake message (RunId empty, stored as NULL), keyed under the message and bound to it in the AAD.
            if (request.IntakeMessageId is not null && request.RunId != Guid.Empty)
            {
                return new ArtifactWriteResult(null, ArtifactErrorCodes.WriteFailed);
            }

            var row = new NewArtifactRow(
                artifactId, request.TenantId, request.ProjectId, request.RunId, request.NodeKey, request.ToolVersionId,
                request.Plaintext.LongLength, request.RecordCount, _time.GetUtcNow().UtcDateTime.AddDays(retention), request.ContentType, request.IntakeMessageId);
            var refused = await _metadata.InsertPendingWithinQuotaAsync(row, _limits.MaxArtifactsPerRun, _limits.MaxBytesPerRun, _limits.MaxBytesPerTenant, cancellationToken).ConfigureAwait(false);
            if (refused is not null)
            {
                return new ArtifactWriteResult(null, refused);
            }

            var key = request.IntakeMessageId is { } messageId
                ? ArtifactKey.ForIntake(request.TenantId, request.ProjectId, messageId, artifactId)
                : ArtifactKey.From(request.TenantId, request.ProjectId, request.RunId, request.NodeKey, artifactId);
            var sealedArtifact = EnvelopeCrypto.Encrypt(_ring, EnvelopeCrypto.Aad(request.TenantId, request.ProjectId, request.IntakeMessageId ?? request.RunId, artifactId), request.Plaintext);
            var stored = await _store.PutAsync(key, sealedArtifact.Ciphertext, cancellationToken).ConfigureAwait(false);
            if (stored != sealedArtifact.Ciphertext.LongLength)
            {
                _logger.LogError("Artifact {ArtifactId}: the backend stored {Stored} bytes, expected {Expected}; the row stays Pending.", artifactId, stored, sealedArtifact.Ciphertext.LongLength);
                return new ArtifactWriteResult(null, ArtifactErrorCodes.WriteFailed);
            }

            await _metadata.CommitAsync(request.TenantId, artifactId, sealedArtifact.Crypto, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Artifact {ArtifactId} committed for run {RunId}: {Records} record(s), {Bytes} byte(s).", artifactId, request.RunId, request.RecordCount, request.Plaintext.Length);
            return new ArtifactWriteResult(artifactId, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Artifact write for run {RunId} failed; nothing is readable.", request.RunId);
            return new ArtifactWriteResult(null, ArtifactErrorCodes.WriteFailed);
        }
    }
}

/// <summary>Reads and decrypts artifacts: Committed only, never past the effective expiry, hash then AAD-bound decrypt (C38, C39, C42).</summary>
public sealed class ArtifactContentReader : IArtifactContentReader
{
    private readonly IArtifactReader _reader;
    private readonly IArtifactMetadataReader _metadata;
    private readonly KeyRing _ring;
    private readonly TimeProvider _time;

    /// <summary>Creates the reader.</summary>
    /// <param name="reader">The read-only backend.</param>
    /// <param name="metadata">The metadata reader.</param>
    /// <param name="ring">The key ring.</param>
    /// <param name="time">The clock.</param>
    public ArtifactContentReader(IArtifactReader reader, IArtifactMetadataReader metadata, KeyRing ring, TimeProvider time)
    {
        _reader = reader;
        _metadata = metadata;
        _ring = ring;
        _time = time;
    }

    /// <inheritdoc/>
    public async Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        var row = await _metadata.FindAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
        return row is { State: ArtifactStates.Committed, Crypto: not null } && _time.GetUtcNow().UtcDateTime < row.EffectiveExpiresAt ? row : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Rebuild the key from the row's Guid columns and read the object; a missing object is NotFound, any other backend failure is Unavailable (S2).
    /// 2. Verify the hash, unwrap the data key and decrypt with the AAD rebuilt from the row's own ids.
    /// </remarks>
    public async Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken)
    {
        byte[]? stored;
        try
        {
            stored = await _reader.GetAsync(metadata.Key, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ArtifactException)
        {
            throw new ArtifactException(ArtifactErrorCodes.Unavailable);
        }

        if (stored is null)
        {
            throw new ArtifactException(ArtifactErrorCodes.NotFound);
        }

        return EnvelopeCrypto.Decrypt(_ring, EnvelopeCrypto.Aad(metadata.TenantId, metadata.ProjectId, metadata.OwnerId, metadata.ArtifactId), metadata.Crypto!, stored);
    }
}

/// <summary>Deletes expired artifacts: the object first, then the row to Deleted (C39, C50).</summary>
public sealed class ArtifactPurgeService
{
    private readonly IArtifactStore _store;
    private readonly IArtifactMetadataStore _metadata;
    private readonly TimeProvider _time;
    private readonly ILogger<ArtifactPurgeService> _logger;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTime> _backedOff = new();

    /// <summary>How long a row whose delete failed is left alone before it is tried again (S13).</summary>
    public static readonly TimeSpan FailureBackoff = TimeSpan.FromMinutes(15);

    /// <summary>Creates the purge.</summary>
    /// <param name="store">The backend (delete).</param>
    /// <param name="metadata">The metadata store.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Logger (counts and ids only).</param>
    public ArtifactPurgeService(IArtifactStore store, IArtifactMetadataStore metadata, TimeProvider time, ILogger<ArtifactPurgeService> logger)
    {
        _store = store;
        _metadata = metadata;
        _time = time;
        _logger = logger;
    }

    /// <summary>Purges one batch.</summary>
    /// <param name="batchSize">Rows per batch (500 in production).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The number of artifacts deleted.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Select Committed rows past the effective expiry (ExpiresAt, or CreatedAt plus the tenant's CURRENT retention) and Pending rows older than one hour.
    /// 2. For each, delete the object by the key rebuilt from the row's Guid columns (a missing object is success), then set the row Deleted.
    /// 3. A failure on one row is logged and the batch goes on; the row is skipped for the rest of the pass and backed off for 15 minutes, and the selection asks for
    ///    that many extra rows, so a stuck row can never occupy the batch and stall the rest (S13).
    /// </remarks>
    public async Task<int> PurgeOnceAsync(int batchSize, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var entry in _backedOff.Where(e => e.Value <= now).ToList())
        {
            _backedOff.TryRemove(entry.Key, out _);
        }

        var skipped = _backedOff.Count;
        var candidates = await _metadata.ListPurgeCandidatesAsync(now, batchSize + skipped, cancellationToken).ConfigureAwait(false);
        var rows = candidates.Where(r => !_backedOff.ContainsKey(r.ArtifactId)).Take(batchSize).ToList();
        var deleted = 0;
        foreach (var row in rows)
        {
            try
            {
                await _store.DeleteAsync(row.Key, cancellationToken).ConfigureAwait(false);
                await _metadata.MarkDeletedAsync(row.TenantId, row.ArtifactId, now, cancellationToken).ConfigureAwait(false);
                deleted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _backedOff[row.ArtifactId] = now + FailureBackoff;
                _logger.LogWarning(ex, "Artifact purge: artifact {ArtifactId} could not be deleted; it is skipped for {Minutes} minutes.", row.ArtifactId, FailureBackoff.TotalMinutes);
            }
        }

        if (deleted > 0)
        {
            _logger.LogInformation("Artifact purge removed {Count} artifact(s).", deleted);
        }

        return deleted;
    }
}

/// <summary>Re-wraps stored data keys with the active KEK (rotation): SQL only, no object is rewritten (Q5).</summary>
public sealed class ArtifactKeyRewrapService
{
    private readonly IArtifactMetadataStore _metadata;
    private readonly KeyRing _ring;
    private readonly ILogger<ArtifactKeyRewrapService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="metadata">The metadata store.</param>
    /// <param name="ring">The key ring (must hold every KEK still named by a row, and the active one).</param>
    /// <param name="logger">Logger (counts only).</param>
    public ArtifactKeyRewrapService(IArtifactMetadataStore metadata, KeyRing ring, ILogger<ArtifactKeyRewrapService> logger)
    {
        _metadata = metadata;
        _ring = ring;
        _logger = logger;
    }

    /// <summary>Re-wraps up to <paramref name="maxRows"/> rows.</summary>
    /// <param name="maxRows">The most rows to examine in this run.</param>
    /// <param name="tenantId">Limit the run to one tenant (tests); null for every tenant (the command line).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Rows changed and rows that failed (a row whose KEK is missing is an error and is left as it is).</returns>
    /// <remarks>
    /// Steps:
    /// 1. List Committed rows wrapped by a KEK other than the active one, in id order, from a cursor (a failed row is never listed twice).
    /// 2. For each, unwrap with the old KEK (AAD from the row's ids) and wrap with the active KEK; update only when the row still names the old KEK.
    /// 3. A missing KEK or a failed unwrap counts as a failure; nothing is guessed and nothing is rewritten in plaintext.
    /// </remarks>
    public async Task<(int Changed, int Failed)> RewrapAsync(int maxRows, Guid? tenantId, CancellationToken cancellationToken)
    {
        var changed = 0;
        var failed = 0;
        var remaining = maxRows;
        Guid? cursor = null;
        while (remaining > 0)
        {
            var rows = await _metadata.ListRewrapCandidatesAsync(_ring.ActiveKekId, tenantId, cursor, Math.Min(remaining, 500), cancellationToken).ConfigureAwait(false);
            if (rows.Count == 0)
            {
                break;
            }

            foreach (var row in rows)
            {
                cursor = row.ArtifactId;
                try
                {
                    var rewrapped = EnvelopeCrypto.Rewrap(_ring, EnvelopeCrypto.Aad(row.TenantId, row.ProjectId, row.OwnerId, row.ArtifactId), row.Crypto!);
                    if (await _metadata.UpdateWrapAsync(row.TenantId, row.ArtifactId, row.Crypto!.KekId, rewrapped, cancellationToken).ConfigureAwait(false))
                    {
                        changed++;
                    }
                }
                catch (ArtifactException ex)
                {
                    failed++;
                    _logger.LogError("Artifact {ArtifactId} could not be re-wrapped: {Code}.", row.ArtifactId, ex.Code);
                }

                remaining--;
            }
        }

        _logger.LogInformation("Artifact key re-wrap finished: {Changed} changed, {Failed} failed.", changed, failed);
        return (changed, failed);
    }
}
