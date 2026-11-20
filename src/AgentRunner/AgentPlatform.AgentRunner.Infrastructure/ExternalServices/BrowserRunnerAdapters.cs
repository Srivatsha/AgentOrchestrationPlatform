// File: BrowserRunnerAdapters.cs
// The Runner's two adapters for the Browser engine's ports (build-browser-engine part 2):
//   * BrokerSecureValueLeaser (ISecureValueLeaser): leases the secure value of a credential scope from the Credential Broker EXACTLY the way DefinitionToolRuntime does for a
//     connector credential: the Broker token is minted for the run's tenant only (ServiceCallScope.ForTenant), the request carries the run id, the scope with the target type
//     "Browser" and a short time to live, and the lease is revoked when the handle is disposed (the engine disposes it in finally on every path). The revealed copy of the secret is
//     handed out as a fresh SecretText per call and the dictionary Reveal() returns is cleared at once (BE-C22). Nothing is logged.
//   * RunnerBrowserUploadResolver (IBrowserUploadResolver): resolves upload references through the SAME rule every artifact read uses (C42): the artifact must exist in the run's
//     tenant, belong to the run's own project and to the run itself, be Committed and not expired; any other case, and any string that is not an artifact id, is ONE answer (null).
//     A screenshot or trace is not an upload source (only octet-stream and json artifacts); each file is at most 16 MiB and at most ten are resolved.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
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
    /// 2. Request the lease for the run, target type Browser and the tool's scope with the given time to live (the Broker clamps it).
    /// 3. Return a handle whose disposal revokes the lease (never throwing).
    /// </remarks>
    public async Task<ISecureValueLease> LeaseAsync(Guid tenantId, Guid runId, string nodeId, string scopeName, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        using var tenantScope = ServiceCallScope.ForTenant(tenantId);
        var lease = await _broker.RequestAsync(new CredentialLeaseRequest(new RunId(runId), new CredentialScope("Browser", scopeName), timeToLive), cancellationToken).ConfigureAwait(false);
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
