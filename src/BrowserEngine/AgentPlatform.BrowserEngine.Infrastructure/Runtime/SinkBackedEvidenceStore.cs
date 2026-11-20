// File: SinkBackedEvidenceStore.cs
// The IBrowserEvidenceStore of the Runner: stores screenshots, traces and downloads through the Toolkit's binary artifact sink port (the same path every large result takes:
// run scope, encrypted, quota-checked, retained and purged with the run; content type from the kind and the signature checked by the writer, BE-C34, BE-C38). A quota or
// backend failure comes back as a code, never a throw. The kind fixes the content type: png and jpeg images, the trace zip, and opaque bytes for a download.

using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.BrowserEngine.Application.Execution;

namespace AgentPlatform.BrowserEngine.Infrastructure.Runtime;

/// <summary>Stores browser evidence and downloads as artifacts.</summary>
public sealed class SinkBackedEvidenceStore : IBrowserEvidenceStore
{
    private readonly IBinaryArtifactSink _sink;

    /// <summary>Creates the store over the binary sink.</summary>
    /// <param name="sink">The artifact sink of the run.</param>
    public SinkBackedEvidenceStore(IBinaryArtifactSink sink) => _sink = sink;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the kind to its content type (image/png, image/jpeg, application/zip, application/octet-stream).
    /// 2. Hand the bytes to the sink in the run's scope; it checks the type, the signature and the quotas.
    /// 3. Return the artifact id or the sink's code.
    /// </remarks>
    public async Task<BrowserEvidenceResult> StoreAsync(BrowserEvidenceScope scope, BrowserArtifactKind kind, byte[] content, CancellationToken cancellationToken)
    {
        var contentType = kind switch
        {
            BrowserArtifactKind.Png => "image/png",
            BrowserArtifactKind.Jpeg => "image/jpeg",
            BrowserArtifactKind.TraceZip => "application/zip",
            _ => "application/octet-stream",
        };
        var result = await _sink.WriteBinaryAsync(new ArtifactSinkScope(scope.TenantId, scope.RunId, scope.NodeId, scope.ToolVersionId), contentType, content, cancellationToken).ConfigureAwait(false);
        return new BrowserEvidenceResult(result.ArtifactId, result.UnavailableCode);
    }
}
