// File: S3Credentials.cs
// How a host obtains S3 credentials, through one seam (threat model Q1, C52). The Credential Broker returns lease metadata only and
// leases need a Running run, so no host can take S3 keys from it in this release (escalation E3). Instead:
//   * production (Runner and Platform API): workload identity only: web identity (IRSA), an ECS task role or an instance profile.
//     Static keys are REFUSED unless the environment is Development or Artifacts:S3:AllowStaticKeys is true.
//   * Development and tests (MinIO or another S3-compatible service): Artifacts:S3:AccessKeyId and SecretAccessKey from user secrets or
//     environment variables, never from a committed file.
// This file also builds the real client; unit tests build S3ArtifactStore over a fake IAmazonS3 instead.

using Amazon.Runtime;
using Amazon.S3;
using AgentPlatform.Artifacts.Application;

namespace AgentPlatform.Artifacts.S3;

/// <summary>The seam that yields the credentials an S3 client uses.</summary>
public interface IArtifactStoreCredentialSource
{
    /// <summary>Gets the credentials.</summary>
    /// <param name="options">The S3 settings.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns>The credentials.</returns>
    /// <exception cref="InvalidOperationException">When static keys are configured outside Development without AllowStaticKeys.</exception>
    AWSCredentials GetCredentials(S3ArtifactOptions options, string environmentName);
}

/// <summary>The configuration-driven credential source: workload identity, or static keys only where allowed.</summary>
public sealed class ConfiguredArtifactCredentialSource : IArtifactStoreCredentialSource
{
    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. When a static key pair is configured: refuse it unless the environment is Development or AllowStaticKeys is true; otherwise use it.
    /// 2. Otherwise use workload identity: web identity when its token file variable is set, else the ECS task role when its URI variable
    ///    is set, else the instance profile. The general SDK chain (which would also read environment keys and profile files) is not used.
    /// </remarks>
    public AWSCredentials GetCredentials(S3ArtifactOptions options, string environmentName)
    {
        var hasKeys = !string.IsNullOrWhiteSpace(options.AccessKeyId) || !string.IsNullOrWhiteSpace(options.SecretAccessKey);
        if (hasKeys)
        {
            var development = string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase);
            if (!development && !options.AllowStaticKeys)
            {
                throw new InvalidOperationException("Static S3 keys are refused outside Development unless Artifacts:S3:AllowStaticKeys is true; use workload identity.");
            }

            if (string.IsNullOrWhiteSpace(options.AccessKeyId) || string.IsNullOrWhiteSpace(options.SecretAccessKey))
            {
                throw new InvalidOperationException("Artifacts:S3:AccessKeyId and SecretAccessKey must be set together.");
            }

            return new BasicAWSCredentials(options.AccessKeyId, options.SecretAccessKey);
        }

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_WEB_IDENTITY_TOKEN_FILE")))
        {
            return AssumeRoleWithWebIdentityCredentials.FromEnvironmentVariables();
        }

        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_RELATIVE_URI"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_FULL_URI")))
        {
            return new ECSTaskCredentials();
        }

        return new InstanceProfileAWSCredentials();
    }
}

/// <summary>Builds the real S3 client from the settings and a credential source.</summary>
public static class S3ClientFactory
{
    /// <summary>Creates the client.</summary>
    /// <param name="options">The S3 settings.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="credentials">The credential source.</param>
    /// <returns>An S3 client.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the credential source for credentials (this is where static keys outside Development are refused).
    /// 2. Configure the region (default us-east-1), an optional endpoint for S3-compatible services and path-style addressing.
    /// </remarks>
    public static IAmazonS3 Create(S3ArtifactOptions options, string environmentName, IArtifactStoreCredentialSource credentials)
    {
        var config = new AmazonS3Config { ForcePathStyle = options.ForcePathStyle };
        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
        }
        else
        {
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(string.IsNullOrWhiteSpace(options.Region) ? "us-east-1" : options.Region);
        }

        return new AmazonS3Client(credentials.GetCredentials(options, environmentName), config);
    }
}
