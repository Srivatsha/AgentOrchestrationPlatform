// File: ConnectionTestWorker.cs
// The Runner side of "test connection" (build-connector-framework D11; controls C27, C28, C29) and of the credentialed TEST REQUEST of the connection wizard
// (build-connection-wizard, deliverable 7; threat model connection-wizard.md 5.3; controls W11 to W14). The Platform API only INSERTS a Pending row holding ids
// (tenant, connection, revision, requester, kind, method, path) and later reads the row; it never opens a socket to a data source. THIS worker, in the execution zone:
//   1. sweeps: a Running claim older than 2 minutes becomes Expired; finished rows older than 30 days are deleted; an expired row's request path is cleared;
//   2. claims the oldest Pending row with UPDLOCK, READPAST (two Runner instances never claim the same row) and marks it Running;
//   3. RELOADS everything from the ids and the claimed row's tenant (the connection and its revision; nothing in the row is trusted but the ids, the kind, the method and the
//      path, and the path is validated again here);
//   4. sends ONE request: the base URL itself (reachability) or base URL plus the validated path (test request), GET or HEAD only, through the outbound rules, with EVERY
//      redirect refused, authenticated with the connection's credential when its connector manifest declares one AND the binding rule permits (below);
//   5. writes only a generic result code, the HTTP status, the elapsed time, the credential mode and a bounded type-skeleton preview (the columns of migrations 0045 and 0053
//      allow nothing else), and clears the request path.
// A connection or revision that is archived, discarded or gone completes the row as Expired.
//
// Sample request (build-connection-wizard part A2, control W15): a row of Kind SampleRequest is the same one GET or HEAD under the same rules (a Draft's credential only after submission and only to its own destination, every redirect
// refused), and the probe also builds a PROPOSAL of an operation (method, path template, parameter names and types, a schema of types: SampleRequestProposalBuilder; no value of the URL or the
// response) which is written to ProposalJson with the other result columns. The request path is cleared with the row, and runner.connector.fetch-completed records the finished fetch (host only).
//
// Browser start page (build-browser-connection-wizard A2): a row of Kind BrowserOpen is handed, after the same reload from ids and the claimed tenant, to IBrowserStartPageProbe
// (BrowserEngine.Infrastructure), which opens the revision's start URL ONCE in a fresh browser through the tool sessions' launch path, with NO credential (no lease, no Broker call), no
// evidence and no downloads, and closes it on every path. The row gets only the fixed result code (OK, HTTP_STATUS, BROWSER_NAVIGATION_FAILED, BROWSER_BLOCKED, BROWSER_BUSY,
// BROWSER_UNAVAILABLE, BROWSER_LOW_MEMORY), the main document's HTTP status, the elapsed time, CredentialMode NotNeeded and PreviewJson {"sameOrigin":true|false} (nothing else: no page text, title, path or
// query). With no probe composed (the browser engine is off in this Runner) the row completes BROWSER_UNAVAILABLE. runner.connector.fetch-completed records it (host only).
//
// Credentialed test. When the connector manifest's auth type is not "none" and the revision names a credential scope, the worker FIRST asks the binding policy about the
// FINAL URL's host (purpose ConnectionTest, state from the revision: Draft or Active). The binding rule (owner decision 2026-11-20) delivers a credential only to the destination
// of the revision it belongs to: an Active revision's approved destination, or a SUBMITTED Draft's own destination while no Active revision of the tenant binds the scope elsewhere.
// Allowed, it leases the credential from the Credential Broker's RUN-LESS probe route (POST /credentials/probe: the claimed test id and nothing else; the Broker derives tenant,
// scope, revision state AND the destination from the claimed row and decides again), applies it to the one request by the placement code a real call uses, binds it to the host
// (the connect callback asserts it), ALWAYS revokes the lease in a finally, and writes the Runner-side delivery audit record (required) BEFORE anything is sent. Refused (another
// destination, an unsubmitted Draft, a scope bound elsewhere, an unreadable binding), it sends the request WITHOUT the credential, records CredentialMode HostNotAllowed (the
// retired NoAllowedHosts is only read from old rows) and writes the required delivery audit with Outcome Error and the refusal code; the Platform API then explains that the
// credential goes only to the destination of an approved connection.
// Any other problem on the credential path (lease denied or failed, a placement this engine cannot apply such as database-login, a missing secret field, an audit write that failed,
// an unreadable manifest) is the generic CONNECT_FAILED with no status and CredentialMode CredentialFailed, with a reason code only in the platform audit. No body, header, secret,
// Location value or exception text reaches the result, the logs or the row.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Claims and runs Pending connection tests.</summary>
public sealed class ConnectionTestWorker
{
    private readonly string _connectionString;
    private readonly IConnectionStore _connections;
    private readonly ConnectionProbe _probe;
    private readonly ILogger<ConnectionTestWorker> _logger;
    private readonly ConnectorManifestValidator? _validator;
    private readonly IProbeCredentialBrokerClient? _probeLeases;
    private readonly IConnectorSecretDeliveryAudit? _audit;
    private readonly ICredentialHostPolicy? _hostPolicy;
    private readonly IConnectorFetchAudit? _fetchAudit;
    private readonly AgentPlatform.BrowserEngine.Infrastructure.Sessions.IBrowserStartPageProbe? _browserProbe;
    private readonly string _instance = "runner-" + Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Creates the worker.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="probe">The probe (reachability and test request).</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    /// <param name="validator">Validates the connector manifest to read its auth block. Null (with <paramref name="probeLeases"/>) means no credential wiring: every probe is unauthenticated.</param>
    /// <param name="probeLeases">Leases and revokes the run-less probe credential at the Broker. Null means no credential wiring.</param>
    /// <param name="audit">Records the delivery of the credential (required write). Null with a credentialed manifest means the probe fails closed (CONNECT_FAILED).</param>
    /// <param name="hostPolicy">The credential binding policy (the credential goes only to the revision's own destination). Null with a credentialed manifest and scope means the host is refused (the test runs without the credential): a credential is never leased without a host decision.</param>
    /// <param name="fetchAudit">Records the finished sample request in the platform audit (runner.connector.fetch-completed). Null skips it.</param>
    /// <param name="browserProbe">Opens a Browser connection's start page once (kind BrowserOpen). Null (the browser engine is not composed) completes such a row BROWSER_UNAVAILABLE.</param>
    public ConnectionTestWorker(
        string connectionString,
        IConnectionStore connections,
        ConnectionProbe probe,
        ILogger<ConnectionTestWorker> logger,
        ConnectorManifestValidator? validator = null,
        IProbeCredentialBrokerClient? probeLeases = null,
        IConnectorSecretDeliveryAudit? audit = null,
        ICredentialHostPolicy? hostPolicy = null,
        IConnectorFetchAudit? fetchAudit = null,
        AgentPlatform.BrowserEngine.Infrastructure.Sessions.IBrowserStartPageProbe? browserProbe = null)
    {
        _browserProbe = browserProbe;
        _fetchAudit = fetchAudit;
        _connectionString = connectionString;
        _connections = connections;
        _probe = probe;
        _logger = logger;
        _validator = validator;
        _probeLeases = probeLeases;
        _audit = audit;
        _hostPolicy = hostPolicy;
    }

    /// <summary>The identifier this instance writes to ClaimedBy.</summary>
    public string InstanceId => _instance;

    /// <summary>Sweeps stale claims, then claims and completes tests until none is Pending.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of tests completed.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await SweepAsync(cancellationToken).ConfigureAwait(false);
        var done = 0;
        while (!cancellationToken.IsCancellationRequested && await ClaimAsync(cancellationToken).ConfigureAwait(false) is { } claim)
        {
            await CompleteAsync(claim, cancellationToken).ConfigureAwait(false);
            done++;
        }

        return done;
    }

    /// <summary>One claimed test: ids, the kind, the method and the (not yet trusted) request path.</summary>
    /// <param name="TestId">The test.</param>
    /// <param name="TenantId">The row's tenant.</param>
    /// <param name="ConnectionId">The connection.</param>
    /// <param name="RevisionId">The revision to test.</param>
    /// <param name="Kind">Reachability, TestRequest or SampleRequest.</param>
    /// <param name="Method">GET or HEAD, or null.</param>
    /// <param name="Path">The request path and query for a test request; validated again before use.</param>
    public sealed record Claim(Guid TestId, Guid TenantId, Guid ConnectionId, Guid RevisionId, string Kind = "Reachability", string? Method = null, string? Path = null);

    /// <summary>The finished test: the generic probe result, what was done about the credential, and the preview.</summary>
    /// <param name="Result">Code, status and elapsed time.</param>
    /// <param name="CredentialMode">NotNeeded, Used, NoScope, HostNotAllowed or CredentialFailed (the retired NoAllowedHosts is never written any more).</param>
    /// <param name="PreviewJson">The type-skeleton preview, or null.</param>
    /// <param name="ProposalJson">The operation proposal of a sample request, or null.</param>
    private sealed record TestOutcome(ProbeResult Result, string CredentialMode, string? PreviewJson = null, string? ProposalJson = null, int BytesRead = 0);

    /// <summary>Expires stale claims and deletes old finished rows (C29); an expired row's request path is cleared.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME(), RequestPath = NULL
WHERE Status = N'Running' AND ClaimedAt < DATEADD(MINUTE, -2, SYSUTCDATETIME());
DELETE FROM connectors.ConnectionTests WHERE Status IN (N'Completed', N'Expired') AND RequestedAt < DATEADD(DAY, -30, SYSUTCDATETIME());";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Claims the oldest Pending test with UPDLOCK, READPAST so concurrent Runners never take the same row.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="onlyTenantId">Limits the claim to one tenant's rows (tests and diagnostics, so a shared database does not disturb a count); null for every tenant, as the hosted service runs it.</param>
    /// <returns>The claim, or null when nothing is Pending.</returns>
    public async Task<Claim?> ClaimAsync(CancellationToken cancellationToken, Guid? onlyTenantId = null)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
;WITH next AS (
    SELECT TOP (1) TestId, TenantId, ConnectionId, RevisionId, Status, ClaimedAt, ClaimedBy, Kind, RequestMethod, RequestPath
    FROM connectors.ConnectionTests WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE Status = N'Pending' AND (@Only IS NULL OR TenantId = @Only) ORDER BY RequestedAt)
UPDATE next SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Who
OUTPUT inserted.TestId, inserted.TenantId, inserted.ConnectionId, inserted.RevisionId, inserted.Kind, inserted.RequestMethod, inserted.RequestPath;";
        command.Parameters.AddWithValue("@Who", _instance);
        command.Parameters.AddWithValue("@Only", (object?)onlyTenantId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new Claim(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6))
            : null;
    }

    /// <summary>Reloads the connection and revision from the ids, runs the one request, and writes the generic result.</summary>
    /// <param name="claim">The claimed row's ids, kind, method and path.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the connection by id AND the row's tenant; an archived or missing connection, or a revision that is not Draft or Active, expires the test.
    /// 2. Run the test (see <see cref="RunTestAsync"/>): the target, the credential decision, the one request.
    /// 3. Write Completed with only the result code, the HTTP status, the elapsed milliseconds, the credential mode and the preview, and clear the request path.
    /// </remarks>
    public async Task CompleteAsync(Claim claim, CancellationToken cancellationToken)
    {
        var detail = await _connections.FindAsync(claim.TenantId, claim.ConnectionId, cancellationToken).ConfigureAwait(false);
        var revision = detail?.Revisions.FirstOrDefault(r => r.RevisionId == claim.RevisionId && r.Status is "Draft" or "Active");
        if (detail is null || detail.Connection.IsArchived || revision is null)
        {
            await WriteAsync(claim.TestId, null, cancellationToken).ConfigureAwait(false);
            return;
        }

        TestOutcome outcome;
        try
        {
            outcome = string.Equals(claim.Kind, "BrowserOpen", StringComparison.Ordinal)
                ? await RunBrowserOpenAsync(claim, detail, revision, cancellationToken).ConfigureAwait(false)
                : await RunTestAsync(claim, detail, revision, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Type only: the exception of a credentialed probe could carry request text, so nothing but its type is logged.
            _logger.LogWarning("Connection test {TestId} failed unexpectedly ({FailureType}).", claim.TestId, ex.GetType().Name);
            outcome = new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        _logger.LogInformation("Connection test {TestId} finished with {Code} (credential mode {Mode}).", claim.TestId, outcome.Result.ResultCode, outcome.CredentialMode);
        await WriteAsync(claim.TestId, outcome, cancellationToken).ConfigureAwait(false);
        if (_fetchAudit is not null && string.Equals(claim.Kind, "BrowserOpen", StringComparison.Ordinal))
        {
            // build-browser-connection-wizard A2: the start-page open is an outbound fetch made for the wizard; record it (host only, result code, no credential).
            var browserHost = Uri.TryCreate(revision.BaseUrl, UriKind.Absolute, out var startUri) ? CredentialHostNormalizer.FromUrl(startUri).Value?.Display : null;
            await _fetchAudit.RecordAsync(new ConnectorFetchCompleted(claim.TenantId, "BrowserOpen", claim.TestId, browserHost, outcome.Result.ResultCode, 0, false), cancellationToken).ConfigureAwait(false);
        }

        if (_fetchAudit is not null && string.Equals(claim.Kind, "SampleRequest", StringComparison.Ordinal))
        {
            // build-connection-wizard: the sample request is an outbound fetch made for the wizard; record it (host only, result code, bytes, whether a credential was attached).
            var host = Uri.TryCreate(revision.BaseUrl, UriKind.Absolute, out var baseUri) ? CredentialHostNormalizer.FromUrl(baseUri).Value?.Display : null;
            await _fetchAudit.RecordAsync(new ConnectorFetchCompleted(claim.TenantId, "SampleRequest", claim.TestId, host, outcome.Result.ResultCode, outcome.BytesRead, string.Equals(outcome.CredentialMode, "Used", StringComparison.Ordinal)), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Runs a BrowserOpen test: opens the revision's start page once through the browser probe, with no credential.</summary>
    /// <param name="claim">The claimed test.</param>
    /// <param name="detail">The reloaded connection.</param>
    /// <param name="revision">The reloaded revision (its base URL is the start URL).</param>
    /// <param name="cancellationToken">Cancellation of the worker.</param>
    /// <returns>The outcome: a fixed code, the status, the elapsed time, NotNeeded and the sameOrigin preview.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No probe composed, or a definition that is not a Browser one (read again from the definition version in force): BROWSER_UNAVAILABLE, nothing started.
    /// 2. Hand the probe the ids and the revision's start URL (never a URL from the row); it returns only a code, a status, the elapsed time and sameOrigin.
    /// 3. Keep exactly those: PreviewJson is {"sameOrigin":true|false} when a page was reached, else null. No credential is leased and no Broker call is made.
    /// </remarks>
    private async Task<TestOutcome> RunBrowserOpenAsync(Claim claim, ConnectionDetail detail, ConnectionRevisionRecord revision, CancellationToken cancellationToken)
    {
        var version = await _connections.FindSchemaVersionAsync(claim.TenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (_browserProbe is null || version is null || !string.Equals(version.Engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal))
        {
            return new TestOutcome(new ProbeResult("BROWSER_UNAVAILABLE", null, 0), "NotNeeded");
        }

        var found = await _browserProbe.ProbeAsync(claim.TenantId, claim.ConnectionId, revision.RevisionId, claim.TestId, revision.BaseUrl, cancellationToken).ConfigureAwait(false);
        var preview = found.SameOrigin is { } same ? "{\"sameOrigin\":" + (same ? "true" : "false") + "}" : null;
        return new TestOutcome(new ProbeResult(found.Code, found.HttpStatus, found.ElapsedMs), "NotNeeded", preview);
    }

    /// <summary>The generic result of any problem on the credential path (no status, no text).</summary>
    private static ProbeResult CredentialPathFailed() => new("CONNECT_FAILED", null, 0);

    /// <summary>Runs the one request of a claimed test: builds and validates the target, decides about the credential, sends.</summary>
    /// <param name="claim">The claimed test.</param>
    /// <param name="detail">The reloaded connection.</param>
    /// <param name="revision">The reloaded revision.</param>
    /// <param name="cancellationToken">Cancellation of the worker.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Target: the base URL for a reachability test; for a test request the base URL plus the path, which must pass the test path rule AGAIN here and stay under the base URL
    ///    (origin and base path); GET or HEAD only. Anything else is CONNECT_FAILED with nothing sent.
    /// 2. No credential wiring (no validator or probe client): the unauthenticated request.
    /// 3. Read and validate the connection's connector manifest (an unreadable one fails closed). Auth type none: unauthenticated (NotNeeded). No credential scope on the revision: unauthenticated (NoScope).
    /// 4. A placement this engine cannot apply (database-login) is refused before any lease: audited, CredentialFailed. No audit sink: fail closed.
    /// 5. Binding: ask the policy about the final URL's host against the revision's own destination (a Draft only after submission, except Option 2: an unsubmitted Draft at an exact approved destination of the scope may probe). A refusal sends the request WITHOUT the credential (HostNotAllowed) after
    ///    the required delivery audit (Outcome Error and the reason code).
    /// 6. Allowed: lease the probe credential, build it for the placement (the revealed copy is cleared at once), write the required delivery audit BEFORE the request, send with the
    ///    credential bound to the host, and revoke the lease in a finally on every path.
    /// </remarks>
    private async Task<TestOutcome> RunTestAsync(Claim claim, ConnectionDetail detail, ConnectionRevisionRecord revision, CancellationToken cancellationToken)
    {
        var readPreview = !string.Equals(claim.Kind, "Reachability", StringComparison.Ordinal);
        var method = string.Equals(claim.Method, "HEAD", StringComparison.Ordinal) ? HttpMethod.Head : HttpMethod.Get;
        string finalUrl;
        if (!readPreview)
        {
            finalUrl = revision.BaseUrl;
        }
        else
        {
            if ((claim.Method is not null && claim.Method is not ("GET" or "HEAD")) || TestRequestPathRule.Check(claim.Path) is not null)
            {
                return new TestOutcome(CredentialPathFailed(), "NotNeeded");
            }

            finalUrl = revision.BaseUrl.TrimEnd('/') + claim.Path;
            if (DefinitionRequestBuilder.OriginCheck(revision.BaseUrl, finalUrl) is not null)
            {
                return new TestOutcome(CredentialPathFailed(), "NotNeeded");
            }
        }

        if (_validator is null || _probeLeases is null)
        {
            return await SendAsync(claim, revision, finalUrl, method, null, readPreview, "NotNeeded", cancellationToken).ConfigureAwait(false);
        }

        var version = await _connections.FindSchemaVersionAsync(claim.TenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        var registered = new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [version.Engine] = new HashSet<string>(StringComparer.Ordinal) { version.Provider },
        });
        var validation = _validator.Validate(version.ManifestJson, registered, version.Engine, version.Provider);
        if (!validation.IsValid || validation.Manifest is null)
        {
            _logger.LogWarning("Connection test {TestId}: the connector manifest could not be read; the test fails closed.", claim.TestId);
            return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        var auth = validation.Manifest.Auth;
        // WA-F05: the Runner repeats the Platform API's path rule INCLUDING the credential parameter name (an apiKey in the query), before any credential can be leased.
        if (readPreview && TestRequestPathRule.Check(claim.Path, string.Equals(auth.PlacementIn, "query", StringComparison.Ordinal) ? auth.PlacementName : null) is not null)
        {
            return new TestOutcome(CredentialPathFailed(), "NotNeeded");
        }

        if (string.Equals(auth.Type, "none", StringComparison.Ordinal))
        {
            return await SendAsync(claim, revision, finalUrl, method, null, readPreview, "NotNeeded", cancellationToken).ConfigureAwait(false);
        }

        if (revision.CredentialTargetType is null || revision.CredentialScopeName is null)
        {
            // A scope-less revision of a credentialed connector shows the target's own 401: the test says so (NoScope).
            return await SendAsync(claim, revision, finalUrl, method, null, readPreview, "NoScope", cancellationToken).ConfigureAwait(false);
        }

        var placement = auth.PlacementIn ?? auth.Type;
        if (!ConnectorCredential.IsSupported(auth))
        {
            await RecordDeliveryAsync(claim, detail, revision, null, false, "PlacementUnsupported", placement, required: false, null, null, cancellationToken).ConfigureAwait(false);
            return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        if (_audit is null)
        {
            _logger.LogError("Connection test {TestId}: no audit sink is configured for credential delivery; the test fails closed.", claim.TestId);
            return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        // Destination binding (owner decision 2026-11-20, supersedes W12): decided on the FINAL URL's destination BEFORE any lease. No policy is a refusal (Unavailable), never an allow.
        var uri = new Uri(finalUrl);
        var host = CredentialHostNormalizer.FromUrl(uri).Value;
        // WA-F10: every known kind is mapped explicitly; an unknown kind is refused (no credential), never treated as a reachability test.
        CredentialHostPurpose? purpose = claim.Kind switch
        {
            "Reachability" => CredentialHostPurpose.ConnectionTest,
            "SampleRequest" => CredentialHostPurpose.SampleRequest,
            "TestRequest" => CredentialHostPurpose.TestRequest,
            _ => null,
        };
        var decision = host is null || purpose is null
            ? CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid)
            : _hostPolicy is null
                ? CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable)
                : await _hostPolicy.EvaluateAsync(
                    new CredentialHostQuery(
                        claim.TenantId, revision.CredentialTargetType, revision.CredentialScopeName, host,
                        string.Equals(revision.Status, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft,
                        // The binding rule reads the revision row: a Draft only after submission, for its own destination only (D1).
                        purpose!.Value, claim.RevisionId),
                    cancellationToken).ConfigureAwait(false);
        if (!decision.MayDeliver)
        {
            const string mode = "HostNotAllowed";
            try
            {
                await RecordDeliveryAsync(claim, detail, revision, null, false, decision.ReasonCode ?? "Refused", placement, required: true, "Refused", host?.Display, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Connection test {TestId}: the refused-delivery audit record could not be written ({FailureType}); nothing was sent.", claim.TestId, ex.GetType().Name);
                return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
            }

            return await SendAsync(claim, revision, finalUrl, method, null, readPreview, mode, cancellationToken).ConfigureAwait(false);
        }

        ProbeCredentialLease lease;
        try
        {
            using var tenantScope = ServiceCallScope.ForTenant(claim.TenantId);
            lease = await _probeLeases.RequestProbeAsync(claim.TestId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Connection test {TestId}: the probe credential could not be leased ({FailureType}).", claim.TestId, ex.GetType().Name);
            await RecordDeliveryAsync(claim, detail, revision, null, false, ex is CredentialCheckoutDeniedException ? "LeaseDenied" : "LeaseFailed", placement, required: false, decision.HostPolicy, host?.Display, cancellationToken).ConfigureAwait(false);
            return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
        }

        try
        {
            var fields = lease.Secret?.Reveal();
            if (fields is null || fields.Count == 0)
            {
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, false, "NoSecretDelivered", placement, required: false, decision.HostPolicy, host?.Display, cancellationToken).ConfigureAwait(false);
                return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
            }

            ConnectorCredentialResult created;
            try
            {
                created = ConnectorCredential.Create(auth, fields);
            }
            finally
            {
                fields.Clear();
            }

            if (!created.IsOk || created.Credential is null)
            {
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, false, "SecretFieldMissing", placement, required: false, decision.HostPolicy, host?.Display, cancellationToken).ConfigureAwait(false);
                return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
            }

            try
            {
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, true, null, placement, required: true, decision.HostPolicy, host?.Display, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Connection test {TestId}: the credential delivery audit record could not be written ({FailureType}); nothing was sent.", claim.TestId, ex.GetType().Name);
                return new TestOutcome(CredentialPathFailed(), "CredentialFailed");
            }

            return await SendAsync(claim, revision, finalUrl, method, created.Credential, readPreview, "Used", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Revoke on every path: success, rejection, unreachable, cancellation or exception. The client never throws for a Broker failure.
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                using var tenantScope = ServiceCallScope.ForTenant(claim.TenantId);
                await _probeLeases.RevokeProbeAsync(lease.LeaseId, budget.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning("Connection test {TestId}: revoking the probe lease failed ({FailureType}); the Broker's TTL and reaper are the backstop.", claim.TestId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Sends the one request and wraps the answer with the credential mode.</summary>
    private async Task<TestOutcome> SendAsync(Claim claim, ConnectionRevisionRecord revision, string finalUrl, HttpMethod method, ConnectorCredential? credential, bool readPreview, string mode, CancellationToken cancellationToken)
    {
        // A sample request also asks for the operation proposal (structure only, built inside the probe); the path it sees is the validated one RELATIVE to the base URL.
        var samplePath = string.Equals(claim.Kind, "SampleRequest", StringComparison.Ordinal) ? claim.Path : null;
        var outcome = await _probe.SendAsync(new ProbeSend(revision.BaseUrl, finalUrl, method, credential, readPreview, samplePath), cancellationToken).ConfigureAwait(false);
        return new TestOutcome(outcome.Result, mode, outcome.PreviewJson, outcome.ProposalJson, outcome.BytesRead);
    }

    /// <summary>Writes the Runner-side delivery audit record of the test (ids, names, the placement and the normalised destination only; never a value).</summary>
    /// <param name="claim">The claimed test.</param>
    /// <param name="detail">The connection.</param>
    /// <param name="revision">The revision (its scope name is the label).</param>
    /// <param name="leaseId">The lease id, when one was obtained.</param>
    /// <param name="delivered">True when the credential was applied to the request.</param>
    /// <param name="reason">The fixed reason code of a failed or refused delivery.</param>
    /// <param name="placement">The placement label.</param>
    /// <param name="required">True: a failed write throws.</param>
    /// <param name="hostPolicy">Bound or Refused.</param>
    /// <param name="host">The normalised destination, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private Task RecordDeliveryAsync(Claim claim, ConnectionDetail detail, ConnectionRevisionRecord revision, Guid? leaseId, bool delivered, string? reason, string placement, bool required, string? hostPolicy, string? host, CancellationToken cancellationToken) =>
        _audit is null
            ? Task.CompletedTask
            : _audit.RecordAsync(
                new ConnectorSecretDelivery(
                    claim.TenantId, null, "connection-test", "connection:" + detail.Connection.ConnectionId.ToString("D"), "http-api", revision.CredentialScopeName ?? "none", leaseId, delivered, reason, placement, claim.TestId, hostPolicy, host),
                required,
                cancellationToken);

    /// <summary>Writes the end of a test row.</summary>
    /// <remarks>
    /// Steps:
    /// 1. With no outcome the Running row becomes Expired.
    /// 2. With an outcome it becomes Completed with the result code, status, elapsed time, credential mode, response preview and proposal; the request path is cleared either way.
    /// 3. Only a row that is still Running is touched.
    /// </remarks>
    private async Task WriteAsync(Guid testId, TestOutcome? outcome, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = outcome is null
            ? "UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME(), RequestPath = NULL WHERE TestId = @I AND Status = N'Running';"
            : "UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = @C, HttpStatus = @S, ElapsedMs = @E, CredentialMode = @M, PreviewJson = @P, ProposalJson = @PR, RequestPath = NULL WHERE TestId = @I AND Status = N'Running';";
        command.Parameters.AddWithValue("@I", testId);
        if (outcome is not null)
        {
            command.Parameters.AddWithValue("@C", outcome.Result.ResultCode);
            command.Parameters.AddWithValue("@S", (object?)outcome.Result.HttpStatus ?? DBNull.Value);
            command.Parameters.AddWithValue("@E", outcome.Result.ElapsedMs);
            command.Parameters.AddWithValue("@M", outcome.CredentialMode);
            command.Parameters.AddWithValue("@P", (object?)outcome.PreviewJson ?? DBNull.Value);
            command.Parameters.AddWithValue("@PR", (object?)outcome.ProposalJson ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Runs <see cref="ConnectionTestWorker"/> on a short poll in the Runner host.</summary>
public sealed class ConnectionTestHostedService : BackgroundService
{
    private readonly ConnectionTestWorker _worker;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ConnectionTestHostedService> _logger;

    /// <summary>Creates the hosted service.</summary>
    /// <param name="worker">The worker.</param>
    /// <param name="configuration">Host configuration (BackgroundServices:Enabled, ConnectionTests:PollSeconds).</param>
    /// <param name="logger">Logger.</param>
    public ConnectionTestHostedService(ConnectionTestWorker worker, IConfiguration configuration, ILogger<ConnectionTestHostedService> logger)
    {
        _worker = worker;
        _configuration = configuration;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // ConnectionTests:WorkerEnabled (default true) lets a host or a test process switch this one job off without touching the other background services.
        if (!_configuration.AreBackgroundServicesEnabled() || !_configuration.GetValue("ConnectionTests:WorkerEnabled", true))
        {
            return;
        }

        var poll = TimeSpan.FromSeconds(Math.Max(1, _configuration.GetValue("ConnectionTests:PollSeconds", 2)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _worker.RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The connection test worker pass failed; it will retry.");
            }

            try
            {
                await Task.Delay(poll, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
