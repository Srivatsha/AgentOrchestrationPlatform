// File: BrowserRunnerAdapters.cs
// The Runner's two adapters for the Browser engine's ports (build-browser-engine part 2):
//   * BrokerSecureValueLeaser (ISecureValueLeaser): leases the secure value of a Credential asset's scope from the Credential Broker EXACTLY the way DefinitionToolRuntime does for a
//     connector credential: the Broker token is minted for the run's tenant only (ServiceCallScope.ForTenant), the request carries the run id, the asset's target type and scope,
//     the browser CONNECTION id (the Broker binds the lease to that connection's Active revision and destination) and a short time to live, and the lease is revoked when the
//     handle is disposed (the engine disposes it in finally on every path). build-project-connections: the Broker issues the project link's login, so the leased pair can differ from the asset's pointer;
//     nothing here compares the pair, and the handle exposes the ISSUED scope name and the link for the grant audit. The revealed copy of the secret is handed out as a fresh SecretText per call and the dictionary
//     Reveal() returns is cleared at once (BE-C22). Nothing is logged.
//   * SqlCredentialAssetResolver (ICredentialAssetResolver): one parameterized read of assets.Assets for the run's tenant: the run's project row wins over the shared (tenant) row,
//     only a Credential row with both pointer columns counts (anything else, and another project's asset, is the same null). It reads no value column.
//   * RunnerBrowserUploadResolver (IBrowserUploadResolver): resolves upload references through the SAME rule every artifact read uses (C42): the artifact must exist in the run's
//     tenant, belong to the run's own project and to the run itself, be Committed and not expired; any other case, and any string that is not an artifact id, is ONE answer (null).
//     A screenshot or trace is not an upload source (only octet-stream and json artifacts); each file is at most 16 MiB and at most ten are resolved.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>Leases secure text values from the Credential Broker.</summary>
public sealed class BrokerSecureValueLeaser : ISecureValueLeaser
{
    private readonly ICredentialBrokerClient _broker;

    /// <summary>Creates the leaser.</summary>
    /// <param name="broker">The Broker client (signed Runner assertion, service token).</param>
    public BrokerSecureValueLeaser(ICredentialBrokerClient broker) => _broker = broker;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Mint the Broker token for exactly the run's tenant (never from anything the model or a client supplied).
    /// 2. Request the lease for the run, the Credential asset's target type and scope, and the browser CONNECTION id (build-destination-simplification deliverable 4): the Broker
    ///    loads that connection's Active revision in the token's tenant, requires its credential pair to be the asset's, and binds the lease to the revision's start-URL destination
    ///    (D2 refuses a browser lease without a connection). The time to live is clamped by the Broker.
    /// 3. Return a handle whose disposal revokes the lease (never throwing).
    /// </remarks>
    public async Task<ISecureValueLease> LeaseAsync(Guid tenantId, Guid runId, string nodeId, Guid connectionId, CredentialAssetPointer asset, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        using var tenantScope = ServiceCallScope.ForTenant(tenantId);
        CredentialLease lease;
        try
        {
            lease = await _broker.RequestAsync(new CredentialLeaseRequest(new RunId(runId), new CredentialScope(asset.TargetType, asset.ScopeName), timeToLive, connectionId), cancellationToken).ConfigureAwait(false);
        }
        catch (CredentialCheckoutDeniedException denied) when (denied.Code == "LOGIN_NOT_IN_VAULT")
        {
            // build-project-connections R3-B5: the Broker passed every policy check and the vault says the login is not there yet; the browser runtime reports the fixed code and types nothing.
            throw new SecureValueNotInVaultException();
        }

        return new Handle(_broker, lease, tenantId);
    }

    /// <summary>One lease; disposing revokes it.</summary>
    private sealed class Handle : ISecureValueLease
    {
        private readonly ICredentialBrokerClient _broker;
        private readonly CredentialLease _lease;
        private readonly Guid _tenantId;
        private int _revoked;

        /// <summary>Creates the secure-value handle over the Broker client, the leased credential and the run's tenant (the revoke runs under that tenant).</summary>
        public Handle(ICredentialBrokerClient broker, CredentialLease lease, Guid tenantId)
        {
            _broker = broker;
            _lease = lease;
            _tenantId = tenantId;
        }

        /// <inheritdoc/>
        public string? IssuedScopeName => _lease.Scope.ScopeName;

        /// <inheritdoc/>
        public Guid? LinkId => _lease.LinkId;

        /// <inheritdoc/>
        public Guid? LinkRevisionId => _lease.LinkRevisionId;

        /// <inheritdoc/>
        public SecretText? Reveal(string field)
        {
            var fields = _lease.Secret?.Reveal();
            if (fields is null)
            {
                return null;
            }

            try
            {
                return fields.TryGetValue(field, out var value) && !string.IsNullOrEmpty(value) ? new SecretText(value) : null;
            }
            finally
            {
                fields.Clear();
            }
        }

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _revoked, 1) != 0)
            {
                return;
            }

            using var tenantScope = ServiceCallScope.ForTenant(_tenantId);
            await _broker.RevokeAsync(_lease, CancellationToken.None).ConfigureAwait(false);
        }
    }
}

/// <summary>Resolves the Credential asset of a secure text step from assets.Assets (the same narrow read pattern as SqlAssetValueSource).</summary>
public sealed class SqlCredentialAssetResolver : ICredentialAssetResolver
{
    private const byte CredentialType = 5; // ref.AssetTypeCodes: Credential
    private readonly string _connectionString;

    /// <summary>Creates the resolver over the platform database.</summary>
    /// <param name="connectionString">The connection string of the database holding assets.Assets.</param>
    public SqlCredentialAssetResolver(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A blank or over-long name is null (nothing is read).
    /// 2. One parameterized SELECT by tenant and name, rows of the run's project or the shared (tenant) scope only; the project row wins (ORDER BY, TOP 1). Another project's asset is
    ///    never read, so it is the same answer as a missing one.
    /// 3. The winner must be a Credential asset with both pointer columns; anything else is null. No value column is selected.
    /// </remarks>
    public async Task<CredentialAssetPointer?> ResolveAsync(Guid tenantId, Guid projectId, string assetName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(assetName) || assetName.Length > 200)
        {
            return null;
        }

        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT TOP (1) a.AssetId, a.AssetTypeId, a.CredentialTargetType, a.CredentialScopeName FROM assets.Assets a " +
            "WHERE a.TenantId = @T AND a.Name = @N AND (a.ProjectId IS NULL OR a.ProjectId = @P) " +
            "ORDER BY CASE WHEN a.ProjectId IS NULL THEN 1 ELSE 0 END;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", assetName);
        command.Parameters.AddWithValue("@P", projectId == Guid.Empty ? DBNull.Value : (object)projectId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.GetByte(1) != CredentialType || reader.IsDBNull(2) || reader.IsDBNull(3))
        {
            return null;
        }

        return new CredentialAssetPointer(reader.GetGuid(0), reader.GetString(2), reader.GetString(3));
    }
}

/// <summary>Resolves upload references to the files of the run.</summary>
public sealed class RunnerBrowserUploadResolver : IBrowserUploadResolver
{
    private const int MaxFiles = 10;
    private const long MaxFileBytes = 16L * 1024 * 1024;
    private readonly IArtifactContentReader _reader;
    private readonly IRunAttributionReader _attribution;

    /// <summary>Creates the resolver.</summary>
    /// <param name="reader">Finds and decrypts artifacts.</param>
    /// <param name="attribution">The run's own project.</param>
    public RunnerBrowserUploadResolver(IArtifactContentReader reader, IRunAttributionReader attribution)
    {
        _reader = reader;
        _attribution = attribution;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Every reference must parse as an artifact id (a path, a URL or any other text is refused: one answer).
    /// 2. Each artifact must be readable, in the run's tenant, project and run, and of a content type that is a file or a document (never a screenshot or trace); at most ten, 16 MiB each.
    /// 3. Read the plaintext; any read failure is the same answer. The file name is a fixed name from the artifact id and its extension, never anything the page or the model chose.
    /// </remarks>
    public async Task<IReadOnlyList<UploadFile>?> ResolveAsync(Guid tenantId, Guid runId, IReadOnlyList<string> references, CancellationToken cancellationToken)
    {
        if (references.Count is < 1 or > MaxFiles)
        {
            return null;
        }

        var run = await _attribution.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false);
        var files = new List<UploadFile>();
        foreach (var reference in references)
        {
            var text = reference.StartsWith("artifact://", StringComparison.Ordinal) ? reference["artifact://".Length..] : reference;
            if (!Guid.TryParseExact(text, "D", out var artifactId) || artifactId == Guid.Empty)
            {
                return null;
            }

            var metadata = await _reader.FindReadableAsync(tenantId, artifactId, cancellationToken).ConfigureAwait(false);
            // EI-R10: an intake message's artifact is never this run's (explicit, not through its Guid.Empty RunId).
            if (metadata is null || metadata.IntakeMessageId is not null || metadata.TenantId != tenantId || metadata.RunId != runId || metadata.ProjectId != run.ProjectId || metadata.SizeBytes > MaxFileBytes
                || metadata.ContentType is not (ArtifactContentTypes.OctetStream or ArtifactContentTypes.Json))
            {
                return null;
            }

            try
            {
                var bytes = await _reader.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
                files.Add(new UploadFile("upload-" + artifactId.ToString("N")[..8] + "." + ArtifactContentTypes.Extension(metadata.ContentType), bytes));
            }
            catch (ArtifactException)
            {
                return null;
            }
        }

        return files;
    }
}
