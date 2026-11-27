// File: IBrowserEvidenceStore.cs
// Where screenshots, traces and downloads go (build-browser-engine; BE-C34, BE-C36, BE-C38): the artifact store, in the run's scope, with their real content types (image/png,
// image/jpeg, application/zip, application/octet-stream) after migration 0055. The seam keeps the engine independent of the store. Evidence is retained and purged with the
// run, size-capped by the store, and never stored without a signature check. A quota or backend failure comes back as a code, never a throw. The same file holds the two other
// ports the secure paths need: the upload resolver (BE-C43), the Credential asset resolver and the secure value leaser (BE-C22; build-destination-simplification deliverable 4:
// secure text names a Credential asset, and the lease names the browser connection so the Broker binds it to the approved revision).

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

    /// <summary>build-project-connections SE-P12: the scope name the Broker ISSUED (the project link's frozen pair, which can differ from the asset's pointer); null when the lease does not know it. Default null.</summary>
    string? IssuedScopeName => null;

    /// <summary>build-project-connections SE-P12: the project link whose login was issued, or null. Default null.</summary>
    Guid? LinkId => null;

    /// <summary>build-project-connections SE-P12: the Approved link revision the issued pair came from, or null. Default null.</summary>
    Guid? LinkRevisionId => null;
}

/// <summary>What a Credential asset points at (build-destination-simplification deliverable 4): a vault scope, never a secret.</summary>
/// <param name="AssetId">The asset's id (audited; never a value).</param>
/// <param name="TargetType">The Broker target type the asset points at.</param>
/// <param name="ScopeName">The Broker scope name the asset points at (in a lease-granted audit record: the ISSUED scope name when a project link chose the login).</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login was issued (audit of a granted lease only); null otherwise.</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from (audit of a granted lease only); null otherwise.</param>
public sealed record CredentialAssetPointer(Guid AssetId, string TargetType, string ScopeName, Guid? LinkId = null, Guid? LinkRevisionId = null);

/// <summary>Resolves the Credential asset a secure text step names, for the run's tenant and project.</summary>
public interface ICredentialAssetResolver
{
    /// <summary>Finds the Credential asset by name: the run's project's asset when one exists, else the shared (tenant) asset.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context, never from the model).</param>
    /// <param name="projectId">The run's project, or <see cref="Guid.Empty"/> when the run has none (only shared assets are then reachable).</param>
    /// <param name="assetName">The asset name fixed on the tool.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pointer, or null when no such asset is reachable or the winning row is not a Credential asset (one answer).</returns>
    Task<CredentialAssetPointer?> ResolveAsync(Guid tenantId, Guid projectId, string assetName, CancellationToken cancellationToken);
}

/// <summary>Raised by an <see cref="ISecureValueLeaser"/> when the Credential Broker says the login's vault entry does not exist (build-project-connections R3-B5). It carries no name, path or vault text.</summary>
public sealed class SecureValueNotInVaultException : Exception
{
    /// <summary>Creates the exception with a fixed message.</summary>
    public SecureValueNotInVaultException()
        : base("The login is not in the vault yet.")
    {
    }
}

/// <summary>Leases a Credential asset's secret from the Credential Broker for one step, bound to the browser connection.</summary>
public interface ISecureValueLeaser
{
    /// <summary>Leases the asset's scope for the run's tenant only, naming the browser connection so the Broker binds the lease to its Active revision and start-URL destination.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="connectionId">The pinned browser connection (the Broker refuses a browser lease without one, D2).</param>
    /// <param name="asset">The resolved Credential asset (target type and scope).</param>
    /// <param name="timeToLive">The step timeout plus a margin (the Broker clamps it).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The lease; disposing it revokes the lease.</returns>
    /// <exception cref="SecureValueNotInVaultException">The Broker passed every policy check and the vault says the login is not there yet (build-project-connections R3-B5); the caller reports LOGIN_NOT_IN_VAULT and types nothing.</exception>
    /// <exception cref="Exception">The lease was denied or failed; the caller reports a fixed code and types nothing.</exception>
    Task<ISecureValueLease> LeaseAsync(Guid tenantId, Guid runId, string nodeId, Guid connectionId, CredentialAssetPointer asset, TimeSpan timeToLive, CancellationToken cancellationToken);
}
