// File: ProviderArtifactCredentialSource.cs
// S3 credentials from the platform secrets provider (build-vault-secrets), in the order of preference: workload identity first (no stored
// secret), then static keys held in the vault (artifacts/s3-access-key and artifacts/s3-secret-key). Static keys from configuration are not
// read on this path. It lives in this project because this is the only project allowed to touch the AWS SDK types.

using AgentPlatform.Artifacts.Application;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Amazon.Runtime;

namespace AgentPlatform.Artifacts.S3;

/// <summary>S3 credentials: workload identity first, then vault-held static keys.</summary>
public sealed class ProviderArtifactCredentialSource : IArtifactStoreCredentialSource
{
    private readonly IPlatformSecretProvider _provider;
    private readonly IArtifactStoreCredentialSource _workload = new ConfiguredArtifactCredentialSource();

    /// <summary>Creates the source.</summary>
    /// <param name="provider">The secrets provider.</param>
    public ProviderArtifactCredentialSource(IPlatformSecretProvider provider) => _provider = provider;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. When a workload identity signal is present (web identity token file or an ECS task role URI): use the workload identity chain.
    /// 2. Otherwise read the two static key secrets from the provider; when both exist use them.
    /// 3. When the vault holds neither: fall back to the instance profile (the workload chain's last step).
    /// </remarks>
    public AWSCredentials GetCredentials(S3ArtifactOptions options, string environmentName)
    {
        var none = new S3ArtifactOptions();
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_WEB_IDENTITY_TOKEN_FILE"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_RELATIVE_URI"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_FULL_URI")))
        {
            return _workload.GetCredentials(none, environmentName);
        }

        try
        {
            var id = _provider.GetAsync(SecretNames.ArtifactS3AccessKey).GetAwaiter().GetResult();
            var secret = _provider.GetAsync(SecretNames.ArtifactS3SecretKey).GetAwaiter().GetResult();
            return new BasicAWSCredentials(id.Reveal(), secret.Reveal());
        }
        catch (SecretNotFoundException)
        {
            return _workload.GetCredentials(none, environmentName);
        }
    }
}
