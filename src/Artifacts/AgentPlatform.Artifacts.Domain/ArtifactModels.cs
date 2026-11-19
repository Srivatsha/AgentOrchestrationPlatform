// File: ArtifactModels.cs
// Domain types of the artifact store (build-connector-framework D8): the row states, the metadata row, the encryption
// parameters stored beside it, the stable error codes and the exception that carries a code. No behaviour that needs I/O.

namespace AgentPlatform.Artifacts.Domain;

/// <summary>The lifecycle states of an artifact row (migration 0045 CHECK): Pending then Committed then Deleted, forward only.</summary>
public static class ArtifactStates
{
    /// <summary>The row exists; the object may not. Readers never accept it (C39).</summary>
    public const string Pending = "Pending";

    /// <summary>The object is written and verified. The only readable state.</summary>
    public const string Committed = "Committed";

    /// <summary>The object was purged. Never readable.</summary>
    public const string Deleted = "Deleted";
}

/// <summary>Stable machine-readable codes of the artifact store. Messages that carry them hold fixed text only.</summary>
public static class ArtifactErrorCodes
{
    /// <summary>One answer for every not-reachable artifact: missing, foreign tenant, foreign run or project, Pending, Deleted, expired (C42, C47).</summary>
    public const string NotFound = "artifact_not_found";

    /// <summary>Ciphertext did not verify: swapped, tampered, wrong key, hash mismatch (C38).</summary>
    public const string Integrity = "ARTIFACT_INTEGRITY";

    /// <summary>A row names a key-encryption key this host does not hold: an error, never a fallback (C38).</summary>
    public const string KeyMissing = "ARTIFACT_KEY_MISSING";

    /// <summary>Plaintext over the 16 MiB per-artifact limit (C41).</summary>
    public const string TooLarge = "ARTIFACT_TOO_LARGE";

    /// <summary>The run holds 500 artifacts or 512 MiB already (C41).</summary>
    public const string RunQuota = "ARTIFACT_RUN_QUOTA";

    /// <summary>The tenant is at its byte quota (C41).</summary>
    public const string TenantQuota = "ARTIFACT_TENANT_QUOTA";

    /// <summary>The backend or the metadata store failed while writing; nothing is readable (C39).</summary>
    public const string WriteFailed = "ARTIFACT_WRITE_FAILED";

    /// <summary>No artifact backend is configured on this host (Artifacts:Backend unset): nothing is stored and nothing is readable.</summary>
    public const string StoreNotConfigured = "ARTIFACT_STORE_NOT_CONFIGURED";

    /// <summary>The backend failed while reading (access denied, network, timeout): the artifact may be fine but cannot be read now. Distinct from NotFound (S2).</summary>
    public const string Unavailable = "ARTIFACT_UNAVAILABLE";

    /// <summary><c>read_artifact</c> budget for this node visit is spent (C43).</summary>
    public const string ReadBudgetExhausted = "ARTIFACT_READ_BUDGET_EXHAUSTED";
}

/// <summary>An artifact failure with a stable code. The message is fixed text, never content, a key or a path.</summary>
public sealed class ArtifactException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">One of <see cref="ArtifactErrorCodes"/>.</param>
    public ArtifactException(string code)
        : base(code) => Code = code;

    /// <summary>The stable code.</summary>
    public string Code { get; }
}

/// <summary>The encryption parameters of a Committed artifact: the wrapping key id, the wrapped data key, both nonces and the ciphertext hash.</summary>
/// <param name="KekId">Id of the key-encryption key that wrapped the data key.</param>
/// <param name="WrappedDek">The data key sealed with the KEK (ciphertext plus tag).</param>
/// <param name="DekNonce">Nonce of the data-key wrap (12 bytes).</param>
/// <param name="ContentNonce">Nonce of the content encryption (12 bytes).</param>
/// <param name="CiphertextSha256">Lower-case hex SHA-256 of the stored ciphertext.</param>
public sealed record ArtifactCrypto(string KekId, byte[] WrappedDek, byte[] DekNonce, byte[] ContentNonce, string CiphertextSha256);

/// <summary>One artifact metadata row.</summary>
/// <param name="ArtifactId">Id.</param>
/// <param name="TenantId">Tenant.</param>
/// <param name="ProjectId">Project, or null for a project-less run.</param>
/// <param name="RunId">Run; <see cref="Guid.Empty"/> for an artifact owned by an intake message (build-email-intake Q1), so every same-run comparison fails for it.</param>
/// <param name="NodeKey">Guid form of the node id.</param>
/// <param name="ToolVersionId">The tool version that produced it, if any.</param>
/// <param name="State">Pending, Committed or Deleted.</param>
/// <param name="SizeBytes">Plaintext size.</param>
/// <param name="RecordCount">Number of records.</param>
/// <param name="CreatedAt">Creation time (UTC).</param>
/// <param name="ExpiresAt">Expiry stored at write time (UTC).</param>
/// <param name="EffectiveExpiresAt">The earlier of ExpiresAt and CreatedAt plus the tenant's CURRENT retention (so lowering retention applies to old artifacts).</param>
/// <param name="Crypto">Encryption parameters; null while Pending.</param>
/// <param name="IntakeMessageId">The intake message that owns the artifact (an email attachment), or null for a run artifact.</param>
/// <param name="ContentType">The stored content type (application/json for run artifacts; the canonical sniffed type for an email attachment).</param>
public sealed record ArtifactMetadata(
    Guid ArtifactId, Guid TenantId, Guid? ProjectId, Guid RunId, Guid NodeKey, Guid? ToolVersionId, string State, long SizeBytes, int RecordCount,
    DateTime CreatedAt, DateTime ExpiresAt, DateTime EffectiveExpiresAt, ArtifactCrypto? Crypto, Guid? IntakeMessageId = null, string ContentType = "application/json")
{
    /// <summary>The object key rebuilt from the row's own Guid columns (C37, C50): never from text. An intake artifact lives under its message, not a run.</summary>
    public ArtifactKey Key => IntakeMessageId is { } messageId
        ? ArtifactKey.ForIntake(TenantId, ProjectId, messageId, ArtifactId)
        : ArtifactKey.From(TenantId, ProjectId, RunId, NodeKey, ArtifactId);

    /// <summary>The owner Guid bound into the envelope's associated data: the run, or the intake message.</summary>
    public Guid OwnerId => IntakeMessageId ?? RunId;
}
