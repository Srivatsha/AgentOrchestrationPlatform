// File: ArtifactPorts.cs
// The ports of the artifact store (build-connector-framework D8, C37-C41, C48-C50). Everything is addressed by ArtifactKey (backend)
// or by tenant plus artifact id (metadata): there is no overload that takes a path or a free string.
//
// Least privilege (C49): the read-only side (IArtifactReader, IArtifactMetadataReader) is what the Platform API's dependency graph holds.
// The writing side (IArtifactStore, IArtifactMetadataStore) is registered only in the Runner. A host that registers only the reader side
// cannot resolve a writer at all (PlatformApiArchitectureTests.ArtifactStoreIsReadOnlyInApi).

using AgentPlatform.Artifacts.Domain;

namespace AgentPlatform.Artifacts.Application.Interfaces;

/// <summary>Reads ciphertext objects by key. The Platform API holds only this half of the backend.</summary>
public interface IArtifactReader
{
    /// <summary>Reads one object.</summary>
    /// <param name="key">The artifact key.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The stored ciphertext bytes, or null when the object does not exist.</returns>
    Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken);
}

/// <summary>The backend: Local folder or S3. Holds ciphertext only; plaintext never reaches an implementation (C38).</summary>
public interface IArtifactStore : IArtifactReader
{
    /// <summary>Writes one object (overwrites an object of the same key).</summary>
    /// <param name="key">The artifact key.</param>
    /// <param name="ciphertext">The ciphertext (content nonce is stored in the metadata row, the tag is appended here).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The number of bytes stored, so the writer can verify the size.</returns>
    Task<long> PutAsync(ArtifactKey key, byte[] ciphertext, CancellationToken cancellationToken);

    /// <summary>Deletes one object; a missing object is success.</summary>
    /// <param name="key">The artifact key.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    Task DeleteAsync(ArtifactKey key, CancellationToken cancellationToken);
}

/// <summary>The new row a writer inserts as Pending.</summary>
/// <param name="ArtifactId">New id.</param>
/// <param name="TenantId">Tenant (from the run's records).</param>
/// <param name="ProjectId">Project (from the run's records).</param>
/// <param name="RunId">Run.</param>
/// <param name="NodeKey">Guid form of the node id.</param>
/// <param name="ToolVersionId">Producing tool version, or null.</param>
/// <param name="SizeBytes">Plaintext size.</param>
/// <param name="RecordCount">Record count.</param>
/// <param name="ExpiresAt">Expiry (UTC).</param>
/// <param name="ContentType">One of <see cref="ArtifactContentTypes"/> (application/json for run documents; the canonical sniffed type of an email attachment).</param>
/// <param name="IntakeMessageId">The owning intake message for an email attachment (then RunId is Guid.Empty and stored as NULL), or null.</param>
public sealed record NewArtifactRow(Guid ArtifactId, Guid TenantId, Guid? ProjectId, Guid RunId, Guid NodeKey, Guid? ToolVersionId, long SizeBytes, int RecordCount, DateTime ExpiresAt, string ContentType = ArtifactContentTypes.Json, Guid? IntakeMessageId = null);

/// <summary>What a tenant, and one run, hold already (Committed or Pending, not Deleted), for the quotas (C41).</summary>
/// <param name="RunArtifacts">Artifacts of the run.</param>
/// <param name="RunBytes">Plaintext bytes of the run.</param>
/// <param name="TenantBytes">Plaintext bytes of the tenant.</param>
public sealed record ArtifactUsage(int RunArtifacts, long RunBytes, long TenantBytes);

/// <summary>Read side of the metadata (what the Platform API holds). Every method filters by tenant in SQL (C2).</summary>
public interface IArtifactMetadataReader
{
    /// <summary>Finds one artifact row of the tenant, with the effective expiry computed from the tenant's current retention.</summary>
    /// <param name="tenantId">The caller's tenant; a foreign id is simply absent.</param>
    /// <param name="artifactId">The artifact id.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The row in any state, or null.</returns>
    Task<ArtifactMetadata?> FindAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken);
}

/// <summary>Write side of the metadata (the Runner only).</summary>
public interface IArtifactMetadataStore : IArtifactMetadataReader
{
    /// <summary>The tenant's retention in days (1 to 365), 30 when no row exists.</summary>
    Task<int> GetRetentionDaysAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Counts what the run and the tenant hold, for the quotas.</summary>
    Task<ArtifactUsage> GetUsageAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken);

    /// <summary>Inserts the Pending row (step one of the write order, C39).</summary>
    Task InsertPendingAsync(NewArtifactRow row, CancellationToken cancellationToken);

    /// <summary>Checks the quotas and inserts the Pending row as ONE step serialised per tenant (a tenant-scoped applock inside a transaction), so parallel
    /// writers at the boundary cannot all pass the check (S11).</summary>
    /// <param name="row">The row to insert.</param>
    /// <param name="maxArtifactsPerRun">Artifacts per run.</param>
    /// <param name="maxBytesPerRun">Plaintext bytes per run.</param>
    /// <param name="maxBytesPerTenant">Plaintext bytes per tenant.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Null when the row was inserted; otherwise ARTIFACT_RUN_QUOTA or ARTIFACT_TENANT_QUOTA and nothing was inserted.</returns>
    Task<string?> InsertPendingWithinQuotaAsync(NewArtifactRow row, int maxArtifactsPerRun, long maxBytesPerRun, long maxBytesPerTenant, CancellationToken cancellationToken);

    /// <summary>Sets Committed with the encryption parameters (last step of the write order).</summary>
    Task CommitAsync(Guid tenantId, Guid artifactId, ArtifactCrypto crypto, CancellationToken cancellationToken);

    /// <summary>Rows to purge (C50): Committed past the effective expiry, and Pending older than one hour. Oldest first.</summary>
    Task<IReadOnlyList<ArtifactMetadata>> ListPurgeCandidatesAsync(DateTime now, int take, CancellationToken cancellationToken);

    /// <summary>Sets Deleted and DeletedAt after the object is gone.</summary>
    Task MarkDeletedAsync(Guid tenantId, Guid artifactId, DateTime now, CancellationToken cancellationToken);

    /// <summary>Committed rows wrapped by a KEK other than <paramref name="activeKekId"/>, for re-wrapping, ordered by id, optionally of one tenant,
    /// starting after <paramref name="afterArtifactId"/> (a cursor, so rows that fail are not listed again in the same run).</summary>
    Task<IReadOnlyList<ArtifactMetadata>> ListRewrapCandidatesAsync(string activeKekId, Guid? tenantId, Guid? afterArtifactId, int take, CancellationToken cancellationToken);

    /// <summary>Replaces the wrapped key of a row (KekId, WrappedDek, DekNonce) only when it still names <paramref name="expectedKekId"/>.</summary>
    /// <returns>True when a row changed.</returns>
    Task<bool> UpdateWrapAsync(Guid tenantId, Guid artifactId, string expectedKekId, ArtifactCrypto rewrapped, CancellationToken cancellationToken);

    /// <summary>Rows per KEK id for Committed artifacts (a KEK may be removed only at zero).</summary>
    Task<IReadOnlyDictionary<string, int>> CountByKekAsync(CancellationToken cancellationToken);
}

/// <summary>The download audit (C48). Append only.</summary>
public interface IArtifactAccessLog
{
    /// <summary>Appends one row. A failure must propagate: the caller sends no content when the audit cannot be written.</summary>
    /// <param name="tenantId">The artifact's tenant.</param>
    /// <param name="artifactId">The artifact.</param>
    /// <param name="userId">The user from the validated token.</param>
    /// <param name="outcome">Granted, Denied or IntegrityFailed.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task AppendAsync(Guid tenantId, Guid artifactId, Guid userId, string outcome, CancellationToken cancellationToken);
}

/// <summary>The tenant's artifact settings (retention). Written by the Platform API (tenant Admin), read by both hosts.</summary>
public interface IArtifactSettingsStore
{
    /// <summary>Reads the retention in days (30 when the tenant has no row).</summary>
    Task<int> GetRetentionDaysAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Upserts the retention (1 to 365, enforced by a CHECK as well).</summary>
    Task SetRetentionDaysAsync(Guid tenantId, Guid userId, int retentionDays, CancellationToken cancellationToken);
}

/// <summary>What a writer needs to store one result artifact.</summary>
/// <param name="TenantId">Tenant from the run's records.</param>
/// <param name="ProjectId">Project from the run's records.</param>
/// <param name="RunId">Run.</param>
/// <param name="NodeKey">Guid form of the node id.</param>
/// <param name="ToolVersionId">Producing tool version, or null.</param>
/// <param name="RecordCount">Records in the document.</param>
/// <param name="Plaintext">The canonical JSON document bytes, the evidence bytes of a browser artifact, or the attachment bytes of an intake artifact.</param>
/// <param name="ContentType">One of <see cref="ArtifactContentTypes"/>: application/json by default; an intake-only type requires IntakeMessageId.</param>
/// <param name="IntakeMessageId">The owning intake message (build-email-intake Q1; RunId must then be Guid.Empty), or null for a run artifact.</param>
public sealed record ArtifactWriteRequest(Guid TenantId, Guid? ProjectId, Guid RunId, Guid NodeKey, Guid? ToolVersionId, int RecordCount, byte[] Plaintext, string ContentType = ArtifactContentTypes.Json, Guid? IntakeMessageId = null);

/// <summary>The outcome of a write: an id, or a stable unavailable code. Never both.</summary>
/// <param name="ArtifactId">The Committed artifact, or null.</param>
/// <param name="UnavailableCode">The code when nothing was stored, or null.</param>
public sealed record ArtifactWriteResult(Guid? ArtifactId, string? UnavailableCode);

/// <summary>Writes an encrypted artifact: quotas, Pending row, encrypt, backend put, Committed (the Runner only).</summary>
public interface IArtifactWriter
{
    /// <summary>Writes one artifact. Never throws for a quota or a backend failure: it returns the code (the caller shapes the summary from it).</summary>
    /// <param name="request">The artifact.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The result.</returns>
    Task<ArtifactWriteResult> WriteAsync(ArtifactWriteRequest request, CancellationToken cancellationToken);
}

/// <summary>Reads and decrypts artifacts (both hosts; needs the KEK ring and only read ports).</summary>
public interface IArtifactContentReader
{
    /// <summary>Finds the row when it is Committed and not past its effective expiry; otherwise null (one answer for every other case).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="artifactId">The artifact id.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The readable row, or null.</returns>
    Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken);

    /// <summary>Reads the object, verifies the hash, decrypts with the row's AAD and returns the plaintext. Nothing is returned unless every check passes.</summary>
    /// <param name="metadata">A row from <see cref="FindReadableAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The plaintext document bytes.</returns>
    /// <exception cref="Domain.ArtifactException">NotFound when the object is missing, Integrity when verification fails, KeyMissing when the KEK is not held.</exception>
    Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken);
}
