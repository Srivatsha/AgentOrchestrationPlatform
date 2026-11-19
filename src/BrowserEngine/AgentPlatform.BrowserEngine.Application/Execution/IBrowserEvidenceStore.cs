// File: IBrowserEvidenceStore.cs
// Where screenshots, traces and downloads go (build-browser-engine; BE-C34, BE-C36, BE-C38): the artifact store, in the run's scope, with their real content types (image/png,
// image/jpeg, application/zip, application/octet-stream) after migration 0055. The seam keeps the engine independent of the store. Evidence is retained and purged with the
// run, size-capped by the store, and never stored without a signature check. A quota or backend failure comes back as a code, never a throw. The same file holds the two other
// ports the secure paths need: the upload resolver (BE-C43) and the secure value leaser (BE-C22).

namespace AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>Where an evidence artifact belongs.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The node.</param>
/// <param name="ToolVersionId">The tool version that produced it.</param>
public sealed record BrowserEvidenceScope(Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId);

/// <summary>The store's answer: an artifact id, or the code why there is none.</summary>
/// <param name="ArtifactId">The committed artifact, or null.</param>
/// <param name="UnavailableCode">The code when nothing was stored, or null.</param>
public sealed record BrowserEvidenceResult(Guid? ArtifactId, string? UnavailableCode);

/// <summary>What kind of file an evidence artifact is (this fixes its content type).</summary>
public enum BrowserArtifactKind
{
    /// <summary>A PNG screenshot.</summary>
    Png = 0,

    /// <summary>A JPEG screenshot.</summary>
    Jpeg = 1,

    /// <summary>A Playwright trace (zip; credential-bearing, Admin download only).</summary>
    TraceZip = 2,

    /// <summary>A downloaded file (opaque bytes).</summary>
    Download = 3,
}

/// <summary>Stores browser evidence and downloads as artifacts of the run.</summary>
public interface IBrowserEvidenceStore
{
    /// <summary>Stores the bytes.</summary>
    /// <param name="scope">Where it belongs.</param>
    /// <param name="kind">The kind (fixes the content type).</param>
    /// <param name="content">The bytes.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The artifact id, or the code why there is none.</returns>
    Task<BrowserEvidenceResult> StoreAsync(BrowserEvidenceScope scope, BrowserArtifactKind kind, byte[] content, CancellationToken cancellationToken);
}

/// <summary>Resolves upload references to the files of THIS run (BE-C43).</summary>
public interface IBrowserUploadResolver
{
    /// <summary>Reads the referenced artifacts when every one belongs to the run's tenant, project and run.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="references">Artifact ids as text (a string that is not an id is refused).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The files, or null when any reference is not an artifact of this run (one answer for every case).</returns>
    Task<IReadOnlyList<Commands.UploadFile>?> ResolveAsync(Guid tenantId, Guid runId, IReadOnlyList<string> references, CancellationToken cancellationToken);
}

/// <summary>A leased secret for one step. Disposing revokes the lease.</summary>
public interface ISecureValueLease : IAsyncDisposable
{
    /// <summary>Gets a fresh holder with the value of one field of the leased secret.</summary>
    /// <param name="field">username or password.</param>
    /// <returns>The holder, or null when the secret has no such field.</returns>
    Commands.SecretText? Reveal(string field);
}

/// <summary>Leases a credential scope's secret from the Credential Broker for one step.</summary>
public interface ISecureValueLeaser
{
    /// <summary>Leases the scope with the Browser target type for the run's tenant only.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="scopeName">The tool version's pinned scope.</param>
    /// <param name="timeToLive">The step timeout plus a margin (the Broker clamps it).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The lease; disposing it revokes the lease.</returns>
    /// <exception cref="Exception">The lease was denied or failed; the caller reports a fixed code and types nothing.</exception>
    Task<ISecureValueLease> LeaseAsync(Guid tenantId, Guid runId, string nodeId, string scopeName, TimeSpan timeToLive, CancellationToken cancellationToken);
}
