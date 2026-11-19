// File: SinkBackedEvidenceStore.cs
// The part 1 IBrowserEvidenceStore: stores a screenshot through the Toolkit's artifact sink port (the same path the definition engine's large results take: run scope,
// encrypted, quota-checked, retained and purged with the run). The artifact store accepts only application/json until the part 2 migration (BE-C38), so the image is wrapped
// as {"columns":[],"records":[],"truncated":false,"screenshot":{"format","bytesBase64"}}: read_artifact finds no records in it, and the document is served as JSON, never as an
// image that a browser could render from our origin. Part 2 replaces this with image content types. A quota or backend failure comes back as a code, never a throw.

using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.BrowserEngine.Application.Execution;

namespace AgentPlatform.BrowserEngine.Infrastructure.Runtime;

/// <summary>Stores screenshots as run-scoped JSON artifacts.</summary>
public sealed class SinkBackedEvidenceStore : IBrowserEvidenceStore
{
    private readonly IResultArtifactSink _sink;

    /// <summary>Creates the store.</summary>
    /// <param name="sink">The Runner's artifact sink.</param>
    public SinkBackedEvidenceStore(IResultArtifactSink sink) => _sink = sink;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the canonical JSON document around the base64 image (a 16 MiB image becomes about 21 MiB, which the artifact limit may refuse: then the code comes back).
    /// 2. Hand it to the sink in the run's scope with zero records.
    /// </remarks>
    public async Task<BrowserEvidenceResult> StoreScreenshotAsync(BrowserEvidenceScope scope, byte[] image, bool jpeg, CancellationToken cancellationToken)
    {
        var document = JsonSerializer.SerializeToUtf8Bytes(new
        {
            columns = Array.Empty<string>(),
            records = Array.Empty<string>(),
            truncated = false,
            screenshot = new { format = jpeg ? "jpeg" : "png", bytesBase64 = Convert.ToBase64String(image) },
        });
        var result = await _sink.WriteAsync(new ArtifactSinkScope(scope.TenantId, scope.RunId, scope.NodeId, scope.ToolVersionId), document, 0, cancellationToken).ConfigureAwait(false);
        return new BrowserEvidenceResult(result.ArtifactId, result.UnavailableCode);
    }
}
