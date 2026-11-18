// File: DisabledArtifactServices.cs
// What a host registers when Artifacts:Backend is not configured: the artifact feature is off, nothing is stored, nothing is readable.
// The writer answers with the stable code ARTIFACT_STORE_NOT_CONFIGURED (the result summary then carries artifactUnavailable and never
// the full result), and the reader finds nothing (the same artifact_not_found as any other not-reachable artifact).

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;

namespace AgentPlatform.Artifacts.Application.Services;

/// <summary>A writer for a host with no artifact backend.</summary>
public sealed class DisabledArtifactWriter : IArtifactWriter
{
    /// <inheritdoc/>
    public Task<ArtifactWriteResult> WriteAsync(ArtifactWriteRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new ArtifactWriteResult(null, ArtifactErrorCodes.StoreNotConfigured));
}

/// <summary>A content reader for a host with no artifact backend.</summary>
public sealed class DisabledArtifactContentReader : IArtifactContentReader
{
    /// <inheritdoc/>
    public Task<ArtifactMetadata?> FindReadableAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken) =>
        Task.FromResult<ArtifactMetadata?>(null);

    /// <inheritdoc/>
    public Task<byte[]> ReadPlaintextAsync(ArtifactMetadata metadata, CancellationToken cancellationToken) =>
        throw new ArtifactException(ArtifactErrorCodes.NotFound);
}

/// <summary>Exposes only the read half of a backend: the Platform API's dependency graph holds this, never a writer (C49).</summary>
public sealed class ReadOnlyArtifactReader : IArtifactReader
{
    private readonly IArtifactReader _inner;

    /// <summary>Wraps a backend so only reads are reachable through it.</summary>
    /// <param name="inner">The backend; its write methods are never exposed.</param>
    public ReadOnlyArtifactReader(IArtifactReader inner) => _inner = inner;

    /// <inheritdoc/>
    public Task<byte[]?> GetAsync(ArtifactKey key, CancellationToken cancellationToken) => _inner.GetAsync(key, cancellationToken);
}
