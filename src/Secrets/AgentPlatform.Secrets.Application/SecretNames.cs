// File: SecretNames.cs
// The catalog of logical secret names the platform uses. Adapters map each to a physical location; nothing outside an adapter ever sees one.

using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>Logical names of the platform's secrets.</summary>
public static class SecretNames
{
    /// <summary>Artifact key-encryption key ring (JSON key ring).</summary>
    public static readonly SecretName ArtifactKekRing = new("artifacts/kek-ring");

    /// <summary>S3 static access key id (only when workload identity is not available).</summary>
    public static readonly SecretName ArtifactS3AccessKey = new("artifacts/s3-access-key");

    /// <summary>S3 static secret access key (only when workload identity is not available).</summary>
    public static readonly SecretName ArtifactS3SecretKey = new("artifacts/s3-secret-key");

    /// <summary>LLM provider-key key-encryption key ring (JSON key ring).</summary>
    public static readonly SecretName LlmProviderKekRing = new("llm/provider-kek-ring");

    /// <summary>The Runner's service-token signing private key (PEM). Held by the Runner only.</summary>
    public static readonly SecretName RunnerPrivateKey = new("service-auth/runner-private-key");

    /// <summary>The Runner's service-token public key (PEM). The Platform API reads only this.</summary>
    public static readonly SecretName RunnerPublicKey = new("service-auth/runner-public-key");

    /// <summary>The symmetric key that signs and validates dev-issuer user tokens (the placeholder until the real IdP replaces it).</summary>
    public static readonly SecretName UserTokenSigningKey = new("auth/user-token-signing-key");

    /// <summary>The OTLP exporter authentication headers (Observability:Otlp:Headers), a credential for the telemetry backend.</summary>
    public static readonly SecretName OtlpHeaders = new("observability/otlp-headers");

    /// <summary>Gets the name of a component's database connection string secret.</summary>
    /// <param name="component">The component, lower-case (for example "platform", "broker", "runner").</param>
    /// <returns>"db/&lt;component&gt;-connection".</returns>
    public static SecretName DatabaseConnection(string component) => new($"db/{component}-connection");
}
