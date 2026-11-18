// File: ArtifactStorageOptions.cs
// The configuration surface of the artifact store (section "Artifacts", build-connector-framework D8, Q1, Q5, C52). Plain classes so
// the Application layer needs no configuration package; the Infrastructure registration binds them.
//
// No key material and no S3 credential is ever committed: the encryption keys and the static S3 keys come from .NET user secrets or
// environment variables only (docs/connectors/artifact-store.md). Production uses workload identity for S3.
//
//   Artifacts:Backend                                   Local | S3 (unset = artifacts disabled on this host; anything else refuses to start)
//   Artifacts:Local:Root                                folder of the Local backend (required for Local)
//   Artifacts:Local:AllowInProduction                   true to allow Local when the environment is Production
//   Artifacts:S3:BucketName / Prefix / Region / ServiceUrl / ForcePathStyle
//   Artifacts:S3:ServerSideEncryption                   AES256 | aws:kms | None (None only in Development)
//   Artifacts:S3:KmsKeyId                               optional key for aws:kms
//   Artifacts:S3:AccessKeyId / SecretAccessKey          Development only (or AllowStaticKeys=true); user secrets or environment
//   Artifacts:S3:AllowStaticKeys                        explicit opt-in outside Development
//   Artifacts:Encryption:KeyEncryptionKeys:{id}         base64, exactly 32 random bytes
//   Artifacts:Encryption:ActiveKeyEncryptionKeyId       the id new writes use
//   Artifacts:MaxBytesPerTenant                         default 10 GiB

namespace AgentPlatform.Artifacts.Application;

/// <summary>The bound "Artifacts" section.</summary>
public sealed class ArtifactStorageOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Artifacts";

    /// <summary>"Local" or "S3"; null or empty disables artifacts on this host.</summary>
    public string? Backend { get; set; }

    /// <summary>Local backend settings.</summary>
    public LocalArtifactOptions Local { get; set; } = new();

    /// <summary>S3 backend settings.</summary>
    public S3ArtifactOptions S3 { get; set; } = new();

    /// <summary>Encryption settings.</summary>
    public ArtifactEncryptionOptions Encryption { get; set; } = new();

    /// <summary>Per-tenant byte quota (C41).</summary>
    public long MaxBytesPerTenant { get; set; } = 10L * 1024 * 1024 * 1024;
}

/// <summary>The Local folder backend.</summary>
public sealed class LocalArtifactOptions
{
    /// <summary>The root folder.</summary>
    public string? Root { get; set; }

    /// <summary>True to allow Local when the environment is Production.</summary>
    public bool AllowInProduction { get; set; }
}

/// <summary>The S3 backend.</summary>
public sealed class S3ArtifactOptions
{
    /// <summary>Bucket name.</summary>
    public string? BucketName { get; set; }

    /// <summary>Key prefix, empty or ending in "/" (letters, digits, dot, underscore, hyphen, slash).</summary>
    public string? Prefix { get; set; }

    /// <summary>AWS region name.</summary>
    public string? Region { get; set; }

    /// <summary>Endpoint of an S3-compatible service (MinIO in development), or empty for AWS.</summary>
    public string? ServiceUrl { get; set; }

    /// <summary>Path-style addressing (MinIO).</summary>
    public bool ForcePathStyle { get; set; }

    /// <summary>"AES256", "aws:kms" or "None" (None only in Development).</summary>
    public string ServerSideEncryption { get; set; } = "AES256";

    /// <summary>Optional KMS key id for aws:kms.</summary>
    public string? KmsKeyId { get; set; }

    /// <summary>Static access key id (Development, or AllowStaticKeys).</summary>
    public string? AccessKeyId { get; set; }

    /// <summary>Static secret access key (Development, or AllowStaticKeys).</summary>
    public string? SecretAccessKey { get; set; }

    /// <summary>Explicit opt-in to static keys outside Development.</summary>
    public bool AllowStaticKeys { get; set; }
}

/// <summary>Envelope encryption settings.</summary>
public sealed class ArtifactEncryptionOptions
{
    /// <summary>KEK id to base64 key text.</summary>
    public Dictionary<string, string?> KeyEncryptionKeys { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The id new writes use.</summary>
    public string? ActiveKeyEncryptionKeyId { get; set; }
}
