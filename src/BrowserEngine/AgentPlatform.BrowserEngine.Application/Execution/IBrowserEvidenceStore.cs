// File: IBrowserEvidenceStore.cs
// Where screenshots go (build-browser-engine; BE-C34, BE-C38): the artifact store, in the run's scope. The seam keeps the engine independent of the store. In this part
// the store accepts only application/json (the content-type check is widened by the part 2 migration, BE-C38), so the implementation wraps the image as a canonical JSON
// document with a "records": [] member (read_artifact then returns nothing from it) and a screenshot member; part 2 replaces the implementation with real image
// content types without touching callers.

namespace AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>Where one piece of evidence belongs.</summary>
/// <param name="TenantId">The run's tenant (from the validated run context).</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="ToolVersionId">The tool version that produced it.</param>
public sealed record BrowserEvidenceScope(Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId);

/// <summary>The store's answer: an artifact id, or the code why there is none.</summary>
/// <param name="ArtifactId">The committed artifact, or null.</param>
/// <param name="UnavailableCode">The code when nothing was stored, or null.</param>
public sealed record BrowserEvidenceResult(Guid? ArtifactId, string? UnavailableCode);

/// <summary>Stores browser evidence in the artifact store.</summary>
public interface IBrowserEvidenceStore
{
    /// <summary>Stores one screenshot in the run's scope. Never throws for a quota or backend failure: it returns the code.</summary>
    /// <param name="scope">Where it belongs.</param>
    /// <param name="image">The image bytes (already checked by magic number).</param>
    /// <param name="jpeg">True for jpeg, false for png.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The artifact id or the unavailable code.</returns>
    Task<BrowserEvidenceResult> StoreScreenshotAsync(BrowserEvidenceScope scope, byte[] image, bool jpeg, CancellationToken cancellationToken);
}
