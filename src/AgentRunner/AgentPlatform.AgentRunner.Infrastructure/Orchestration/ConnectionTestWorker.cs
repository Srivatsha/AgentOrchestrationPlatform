// File: ConnectionTestWorker.cs
// The Runner side of "test connection" (build-connector-framework D11; controls C27, C28, C29). The Platform API only INSERTS a Pending row holding ids
// (tenant, connection, revision, requester) and later reads the row; it never opens a socket to a data source. THIS worker, in the execution zone:
//   1. sweeps: a Running claim older than 2 minutes becomes Expired; finished rows older than 30 days are deleted;
//   2. claims the oldest Pending row with UPDLOCK, READPAST (two Runner instances never claim the same row) and marks it Running;
//   3. RELOADS everything from the ids and the claimed row's tenant (the connection and its revision; nothing in the row is trusted but the ids);
//   4. runs the reachability probe (egress policy, DNS, TLS, one GET with redirects off, allowed ports only), authenticated with the connection's credential
//      when its connector manifest declares one (build-connector-credentials part 3, below);
//   5. writes only a generic result code, the HTTP status and the elapsed time (the columns of migration 0045 allow nothing else).
// A connection or revision that is archived, discarded or gone completes the row as Expired.
//
// Credentialed test (part 3). When the connector manifest's auth type is not "none" and the revision names a credential scope, the worker leases the
// credential from the Credential Broker's RUN-LESS probe route (POST /credentials/probe: the claimed test id and nothing else; the Broker derives tenant, target
// type and scope from the claimed row), applies it to the one GET by the placement code a real call uses, ALWAYS revokes the lease in a finally, and writes the
// Runner-side delivery audit record (required) BEFORE anything is sent. The result stays one of the existing generic codes: OK, HTTP_STATUS 401/403 (the target
// rejected the credential), the unreachable codes; any problem on the credential path (lease denied or failed, a placement this engine cannot apply such as
// database-login, a missing secret field, an audit write that failed, an unreadable manifest) is the same generic CONNECT_FAILED with no status, with a reason
// code only in the platform audit. No body, header, secret or exception text reaches the result, the logs or the row. A manifest with auth "none", or a revision
// with no credential scope, is probed unauthenticated, exactly as before (a scope-less revision of a credentialed connector then shows the target's own 401).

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
    private readonly string _instance = "runner-" + Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Creates the worker.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="probe">The reachability probe.</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    /// <param name="validator">Validates the connector manifest to read its auth block. Null (with <paramref name="probeLeases"/>) means no credential wiring: every probe is unauthenticated.</param>
    /// <param name="probeLeases">Leases and revokes the run-less probe credential at the Broker. Null means no credential wiring.</param>
    /// <param name="audit">Records the delivery of the credential (required write). Null with a credentialed manifest means the probe fails closed (CONNECT_FAILED).</param>
    public ConnectionTestWorker(
        string connectionString,
        IConnectionStore connections,
        ConnectionProbe probe,
        ILogger<ConnectionTestWorker> logger,
        ConnectorManifestValidator? validator = null,
        IProbeCredentialBrokerClient? probeLeases = null,
        IConnectorSecretDeliveryAudit? audit = null)
    {
        _connectionString = connectionString;
        _connections = connections;
        _probe = probe;
        _logger = logger;
        _validator = validator;
        _probeLeases = probeLeases;
        _audit = audit;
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

    /// <summary>One claimed test: ids only.</summary>
    /// <param name="TestId">The test.</param>
    /// <param name="TenantId">The row's tenant.</param>
    /// <param name="ConnectionId">The connection.</param>
    /// <param name="RevisionId">The revision to test.</param>
    public sealed record Claim(Guid TestId, Guid TenantId, Guid ConnectionId, Guid RevisionId);

    /// <summary>Expires stale claims and deletes old finished rows (C29).</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME()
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
    SELECT TOP (1) TestId, TenantId, ConnectionId, RevisionId, Status, ClaimedAt, ClaimedBy
    FROM connectors.ConnectionTests WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE Status = N'Pending' AND (@Only IS NULL OR TenantId = @Only) ORDER BY RequestedAt)
UPDATE next SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Who
OUTPUT inserted.TestId, inserted.TenantId, inserted.ConnectionId, inserted.RevisionId;";
        command.Parameters.AddWithValue("@Who", _instance);
        command.Parameters.AddWithValue("@Only", (object?)onlyTenantId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new Claim(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3)) : null;
    }

    /// <summary>Reloads the connection and revision from the ids, probes, and writes the generic result.</summary>
    /// <param name="claim">The claimed row's ids.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Load the connection by id AND the row's tenant; an archived or missing connection, or a revision that is not Draft or Active, expires the test.
    /// 2. Probe the revision's base URL (the Runner's own copy of the row, never text from the request), with the leased credential when the manifest needs one.
    /// 3. Write Completed with only the result code, the HTTP status and the elapsed milliseconds.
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

        ProbeResult result;
        try
        {
            result = await ProbeWithCredentialAsync(claim, detail, revision, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Type only: the exception of a credentialed probe could carry request text, so nothing but its type is logged.
            _logger.LogWarning("Connection test {TestId} failed unexpectedly ({FailureType}).", claim.TestId, ex.GetType().Name);
            result = new ProbeResult("CONNECT_FAILED", null, 0);
        }

        _logger.LogInformation("Connection test {TestId} finished with {Code}.", claim.TestId, result.ResultCode);
        await WriteAsync(claim.TestId, result, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The generic result of any problem on the credential path (no status, no text).</summary>
    private static ProbeResult CredentialPathFailed() => new("CONNECT_FAILED", null, 0);

    /// <summary>Probes the revision, leasing the credential first when the connector manifest asks for one.</summary>
    /// <param name="claim">The claimed test (ids only).</param>
    /// <param name="detail">The reloaded connection.</param>
    /// <param name="revision">The reloaded revision.</param>
    /// <param name="cancellationToken">Cancellation of the worker.</param>
    /// <returns>The generic result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No credential wiring (no validator or probe client): the unauthenticated probe of before.
    /// 2. Read the connection's connector manifest (the newest non-archived version of its definition), validate it, and take its auth block. An unreadable
    ///    manifest fails closed (the credential is never silently dropped). Auth type none, a revision without a credential scope, or a revision that is not Active (a Draft has had no maker-checker review, CC-F02): unauthenticated probe, no lease requested.
    /// 3. A placement this engine cannot apply (database-login) is refused before any lease: audited (best effort), CONNECT_FAILED.
    /// 4. Lease the probe credential for the claimed test inside a ServiceCallScope for the row's tenant. A denial or failure is audited and is CONNECT_FAILED.
    /// 5. From here the lease is revoked in a finally on every path. Build the credential for the placement (the revealed field copy is cleared at once);
    ///    a missing field is audited and CONNECT_FAILED. Write the delivery audit with required = true BEFORE the request: a failed write sends nothing.
    /// 6. Probe with the credential and return its generic result.
    /// </remarks>
    private async Task<ProbeResult> ProbeWithCredentialAsync(Claim claim, ConnectionDetail detail, ConnectionRevisionRecord revision, CancellationToken cancellationToken)
    {
        if (_validator is null || _probeLeases is null)
        {
            return await _probe.ProbeAsync(revision.BaseUrl, cancellationToken).ConfigureAwait(false);
        }

        var version = await _connections.FindSchemaVersionAsync(claim.TenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return CredentialPathFailed();
        }

        var registered = new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            [version.Engine] = new HashSet<string>(StringComparer.Ordinal) { version.Provider },
        });
        var validation = _validator.Validate(version.ManifestJson, registered, version.Engine, version.Provider);
        if (!validation.IsValid || validation.Manifest is null)
        {
            _logger.LogWarning("Connection test {TestId}: the connector manifest could not be read; the test fails closed.", claim.TestId);
            return CredentialPathFailed();
        }

        var auth = validation.Manifest.Auth;
        // CC-F02: a credential is leased only for an ACTIVE (published, maker-checked) revision. A Draft is probed without one: the target's own 401 shows as HTTP_STATUS 401.
        if (string.Equals(auth.Type, "none", StringComparison.Ordinal) || revision.CredentialTargetType is null || revision.CredentialScopeName is null
            || !string.Equals(revision.Status, "Active", StringComparison.Ordinal))
        {
            return await _probe.ProbeAsync(revision.BaseUrl, cancellationToken).ConfigureAwait(false);
        }

        var placement = auth.PlacementIn ?? auth.Type;
        if (!ConnectorCredential.IsSupported(auth))
        {
            await RecordDeliveryAsync(claim, detail, revision, null, false, "PlacementUnsupported", placement, required: false, cancellationToken).ConfigureAwait(false);
            return CredentialPathFailed();
        }

        if (_audit is null)
        {
            _logger.LogError("Connection test {TestId}: no audit sink is configured for credential delivery; the test fails closed.", claim.TestId);
            return CredentialPathFailed();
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
            await RecordDeliveryAsync(claim, detail, revision, null, false, ex is CredentialCheckoutDeniedException ? "LeaseDenied" : "LeaseFailed", placement, required: false, cancellationToken).ConfigureAwait(false);
            return CredentialPathFailed();
        }

        try
        {
            var fields = lease.Secret?.Reveal();
            if (fields is null || fields.Count == 0)
            {
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, false, "NoSecretDelivered", placement, required: false, cancellationToken).ConfigureAwait(false);
                return CredentialPathFailed();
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
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, false, "SecretFieldMissing", placement, required: false, cancellationToken).ConfigureAwait(false);
                return CredentialPathFailed();
            }

            try
            {
                await RecordDeliveryAsync(claim, detail, revision, lease.LeaseId, true, null, placement, required: true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Connection test {TestId}: the credential delivery audit record could not be written ({FailureType}); nothing was sent.", claim.TestId, ex.GetType().Name);
                return CredentialPathFailed();
            }

            // The probe's answer is a code, the status number and the elapsed time: it carries no text, so there is nothing for the SecretScrubber to clean;
            // the credential's exact values are never put in a message here (see ScrubValues for the engines that return text).
            return await _probe.ProbeAsync(revision.BaseUrl, cancellationToken, created.Credential).ConfigureAwait(false);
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

    /// <summary>Writes the Runner-side delivery audit record of the probe (ids, names and placement only; never a value).</summary>
    /// <param name="claim">The claimed test.</param>
    /// <param name="detail">The connection.</param>
    /// <param name="revision">The revision (its scope name is the label).</param>
    /// <param name="leaseId">The lease id, when one was obtained.</param>
    /// <param name="delivered">True when the credential was applied to the probe.</param>
    /// <param name="reason">The fixed reason code of a failed delivery.</param>
    /// <param name="placement">The placement label.</param>
    /// <param name="required">True: a failed write throws.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private Task RecordDeliveryAsync(Claim claim, ConnectionDetail detail, ConnectionRevisionRecord revision, Guid? leaseId, bool delivered, string? reason, string placement, bool required, CancellationToken cancellationToken) =>
        _audit is null
            ? Task.CompletedTask
            : _audit.RecordAsync(
                new ConnectorSecretDelivery(
                    claim.TenantId, null, "connection-test", "connection:" + detail.Connection.ConnectionId.ToString("D"), "http-api", revision.CredentialScopeName ?? "none", leaseId, delivered, reason, placement, claim.TestId),
                required,
                cancellationToken);

    private async Task WriteAsync(Guid testId, ProbeResult? result, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = result is null
            ? "UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE TestId = @I AND Status = N'Running';"
            : "UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = @C, HttpStatus = @S, ElapsedMs = @E WHERE TestId = @I AND Status = N'Running';";
        command.Parameters.AddWithValue("@I", testId);
        if (result is not null)
        {
            command.Parameters.AddWithValue("@C", result.ResultCode);
            command.Parameters.AddWithValue("@S", (object?)result.HttpStatus ?? DBNull.Value);
            command.Parameters.AddWithValue("@E", result.ElapsedMs);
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
