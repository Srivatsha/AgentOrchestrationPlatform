// File: S3ArtifactStore.cs
// The S3 backend of the artifact store (build-connector-framework D8, C38, C49, C52). This is the ONLY project that references the AWS
// SDK; everything else sees IArtifactStore. It stores ciphertext only, under {prefix}{ArtifactKey.RelativePath}, with the configured
// server-side encryption header on every put. The Platform API's identity needs s3:GetObject only; the Runner's PutObject, GetObject and
// DeleteObject on the prefix, no ListBucket (the store never lists).
//
// Credentials come through one seam, IArtifactStoreCredentialSource (see S3Credentials.cs): workload identity in production, static keys
// from user secrets or environment only in Development.

using Amazon.S3;
using Amazon.S3.Model;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Artifacts.S3;

/// <summary>Stores artifact ciphertext in an S3 or S3-compatible bucket.</summary>
public sealed class S3ArtifactStore : IArtifactStore
{
    private const long MaxObjectBytes = 16L * 1024 * 1024 + 16;

    private readonly IAmazonS3 _client;
    private readonly string _bucket;
    private readonly string _prefix;
    private readonly ServerSideEncryptionMethod _sse;
    private readonly string? _kmsKeyId;
    private readonly ILogger _logger;

    /// <summary>Creates the store over a client.</summary>
    /// <param name="client">The S3 client (a fake in unit tests).</param>
    /// <param name="options">The S3 settings.</param>
    /// <param name="environmentName">The host environment name; "None" server-side encryption is allowed only in Development.</param>
    /// <param name="logger">Logger (bucket and ids only, never keys or content).</param>
    /// <exception cref="InvalidOperationException">When the bucket, the prefix or the encryption setting is invalid.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require a bucket name and a prefix that is empty or letters, digits, dot, underscore, hyphen and slash without ".." and without a leading slash.
    /// 2. Map the server-side encryption setting; "None" is refused outside Development; anything unknown is refused.
    /// </remarks>
    public S3ArtifactStore(IAmazonS3 client, S3ArtifactOptions options, string environmentName, ILogger logger)
    {
        _client = client;
        _logger = logger;
        _bucket = string.IsNullOrWhiteSpace(options.BucketName) ? throw new InvalidOperationException("Artifacts:S3:BucketName is required.") : options.BucketName;
        _prefix = NormalizePrefix(options.Prefix);
        _kmsKeyId = options.KmsKeyId;
        _sse = options.ServerSideEncryption switch
        {
            "AES256" => ServerSideEncryptionMethod.AES256,
            "aws:kms" => ServerSideEncryptionMethod.AWSKMS,
            "None" when string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase) => ServerSideEncryptionMethod.None,
            "None" => throw new InvalidOperationException("Artifacts:S3:ServerSideEncryption=None is allowed only in Development."),
            _ => throw new InvalidOperationException("Artifacts:S3:ServerSideEncryption must be AES256, aws:kms or None."),
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Put the ciphertext under the prefixed key with the SSE header (the content type is opaque binary).
    /// 2. Return the number of bytes sent, which the writer compares with its ciphertext length.
    /// </remarks>
    public async Task<long> PutAsync(ArtifactKey key, byte[] ciphertext, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream(ciphertext, writable: false);
        var request = new PutObjectRequest
        {
            BucketName = _bucket,
            Key = _prefix + key.RelativePath,
            InputStream = body,
            ContentType = "application/octet-stream",
            ServerSideEncryptionMethod = _sse,
        };
        if (_sse == ServerSideEncryptionMethod.AWSKMS && !string.IsNullOrWhiteSpace(_kmsKeyId))
        {
            request.ServerSideEncryptionKeyManagementServiceKeyId = _kmsKeyId;
        }

        await _client.PutObjectAsync(request, cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Artifact object written to bucket {Bucket}.", _bucket);
        return ciphertext.LongLength;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Get the object; a missing key (NoSuchKey or 404) is null; any other backend failure (403 AccessDenied, 5xx, network) is ArtifactException(Unavailable), never null (S2).
    /// 2. Refuse an object longer than the largest artifact plus its tag, then read it fully into memory.
    /// </remarks>
    public async Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _client.GetObjectAsync(new GetObjectRequest { BucketName = _bucket, Key = _prefix + key.RelativePath }, cancellationToken).ConfigureAwait(false);
            if (response.ContentLength > MaxObjectBytes)
            {
                throw new ArtifactException(ArtifactErrorCodes.Integrity);
            }

            using var buffer = new MemoryStream();
            await response.ResponseStream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            return buffer.Length > MaxObjectBytes ? throw new ArtifactException(ArtifactErrorCodes.Integrity) : buffer.ToArray();
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound || ex.ErrorCode == "NoSuchKey")
        {
            return null;
        }
        catch (Amazon.Runtime.AmazonServiceException)
        {
            throw new ArtifactException(ArtifactErrorCodes.Unavailable);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(ArtifactKey key, CancellationToken cancellationToken)
    {
        try
        {
            await _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucket, Key = _prefix + key.RelativePath }, cancellationToken).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound || ex.ErrorCode == "NoSuchKey")
        {
            // A missing object is success (C50).
        }
    }

    /// <summary>Validates and normalizes the configured key prefix.</summary>
    /// <param name="prefix">The configured prefix, or null.</param>
    /// <returns>The empty string, or a prefix ending in "/".</returns>
    /// <exception cref="InvalidOperationException">When the prefix has a character outside the allowed set, "..", or a leading slash.</exception>
    internal static string NormalizePrefix(string? prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return string.Empty;
        }

        if (prefix.StartsWith('/') || prefix.Contains("..", StringComparison.Ordinal) || !prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '/'))
        {
            throw new InvalidOperationException("Artifacts:S3:Prefix may hold letters, digits, dot, underscore, hyphen and slash only, with no leading slash and no '..'.");
        }

        return prefix.EndsWith('/') ? prefix : prefix + "/";
    }
}
