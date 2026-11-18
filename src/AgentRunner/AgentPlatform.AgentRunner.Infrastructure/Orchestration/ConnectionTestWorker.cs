// File: ConnectionTestWorker.cs
// The Runner side of "test connection" (build-connector-framework D11; controls C27, C28, C29). The Platform API only INSERTS a Pending row holding ids
// (tenant, connection, revision, requester) and later reads the row; it never opens a socket to a data source. THIS worker, in the execution zone:
//   1. sweeps: a Running claim older than 2 minutes becomes Expired; finished rows older than 30 days are deleted;
//   2. claims the oldest Pending row with UPDLOCK, READPAST (two Runner instances never claim the same row) and marks it Running;
//   3. RELOADS everything from the ids and the claimed row's tenant (the connection and its revision; nothing in the row is trusted but the ids);
//   4. runs the reachability probe (egress policy, DNS, TLS, one unauthenticated GET with redirects off, allowed ports only);
//   5. writes only a generic result code, the HTTP status and the elapsed time (the columns of migration 0045 allow nothing else).
// A connection or revision that is archived, discarded or gone completes the row as Expired. No credential is requested: the Broker is not called.

using AgentPlatform.AgentCatalog.Application.Connectors;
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
    private readonly string _instance = "runner-" + Environment.MachineName + "-" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Creates the worker.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="probe">The reachability probe.</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    public ConnectionTestWorker(string connectionString, IConnectionStore connections, ConnectionProbe probe, ILogger<ConnectionTestWorker> logger)
    {
        _connectionString = connectionString;
        _connections = connections;
        _probe = probe;
        _logger = logger;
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
    /// 2. Probe the revision's base URL (the Runner's own copy of the row, never text from the request).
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
            result = await _probe.ProbeAsync(revision.BaseUrl, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Connection test {TestId} failed unexpectedly.", claim.TestId);
            result = new ProbeResult("CONNECT_FAILED", null, 0);
        }

        _logger.LogInformation("Connection test {TestId} finished with {Code}.", claim.TestId, result.ResultCode);
        await WriteAsync(claim.TestId, result, cancellationToken).ConfigureAwait(false);
    }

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
