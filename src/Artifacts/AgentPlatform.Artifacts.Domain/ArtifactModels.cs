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

/// <summary>The content types an artifact may have (migration 0055 repeats the list in SQL): exactly these five, nothing a browser would render from our origin (BE-C38).</summary>
public static class ArtifactContentTypes
{
    /// <summary>The canonical result document.</summary>
    public const string Json = "application/json";

    /// <summary>A PNG image (a browser screenshot).</summary>
    public const string Png = "image/png";

    /// <summary>A JPEG image (a browser screenshot).</summary>
    public const string Jpeg = "image/jpeg";

    /// <summary>A zip (a Playwright trace; credential-bearing, Admin download only).</summary>
    public const string Zip = "application/zip";

    /// <summary>Opaque bytes (a downloaded or uploaded file).</summary>
    public const string OctetStream = "application/octet-stream";

    /// <summary>Tells whether a content type is one of the five.</summary>
    /// <param name="contentType">The content type text (compared ordinally).</param>
    /// <returns>True for an allowed type.</returns>
    public static bool IsAllowed(string? contentType) => contentType is Json or Png or Jpeg or Zip or OctetStream;

    /// <summary>Gets the file extension of a type for the download file name.</summary>
    /// <param name="contentType">The content type.</param>
    /// <returns>json, png, jpg, zip or bin.</returns>
    public static string Extension(string? contentType) => contentType switch { Json => "json", Png => "png", Jpeg => "jpg", Zip => "zip", _ => "bin" };

    /// <summary>Checks that the bytes start like their declared type (PNG and JPEG signatures, the zip local-header signature); JSON and opaque bytes are not sniffed here.</summary>
    /// <param name="contentType">The declared type.</param>
    /// <param name="content">The bytes.</param>
    /// <returns>True when the signature fits (always true for JSON and octet-stream).</returns>
    public static bool SignatureMatches(string contentType, byte[] content) => contentType switch
    {
        Png => content.Length > 8 && content[0] == 0x89 && content[1] == 0x50 && content[2] == 0x4E && content[3] == 0x47,
        Jpeg => content.Length > 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF,
        Zip => content.Length > 4 && content[0] == 0x50 && content[1] == 0x4B,
        _ => true,
    };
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
/// <param name="RunId">Run.</param>
/// <param name="NodeKey">Guid form of the node id.</param>
/// <param name="ToolVersionId">The tool version that produced it, if any.</param>
/// <param name="State">Pending, Committed or Deleted.</param>
/// <param name="SizeBytes">Plaintext size.</param>
/// <param name="RecordCount">Number of records.</param>
/// <param name="CreatedAt">Creation time (UTC).</param>
/// <param name="ExpiresAt">Expiry stored at write time (UTC).</param>
/// <param name="EffectiveExpiresAt">The earlier of ExpiresAt and CreatedAt plus the tenant's CURRENT retention (so lowering retention applies to old artifacts).</param>
/// <param name="Crypto">Encryption parameters; null while Pending.</param>
/// <param name="ContentType">One of <see cref="ArtifactContentTypes"/>; application/json for every artifact written before migration 0055.</param>
public sealed record ArtifactMetadata(
    Guid ArtifactId, Guid TenantId, Guid? ProjectId, Guid RunId, Guid NodeKey, Guid? ToolVersionId, string State, long SizeBytes, int RecordCount,
    DateTime CreatedAt, DateTime ExpiresAt, DateTime EffectiveExpiresAt, ArtifactCrypto? Crypto, string ContentType = ArtifactContentTypes.Json)
{
    /// <summary>The object key rebuilt from the row's own Guid columns (C37, C50): never from text.</summary>
    public ArtifactKey Key => ArtifactKey.From(TenantId, ProjectId, RunId, NodeKey, ArtifactId);
}
