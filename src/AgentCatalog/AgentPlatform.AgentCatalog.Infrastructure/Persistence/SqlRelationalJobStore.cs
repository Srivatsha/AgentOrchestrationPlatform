// File: SqlRelationalJobStore.cs
// SQL Server persistence of the relational Test and Discover JOB ROWS (build-connection-wizard part B; connection-wizard.md 5.6.2, control W40) over connectors.RelationalIntrospectionJobs.
// The Platform API only inserts a row carrying IDS (tenant, connection, revision, requester) and the job kind; it never connects to a customer database, never receives a login, and never writes a
// result column (the Runner claims the row and writes the outcome; the platform restrictions of migrations 0052 and 0055 deny the Platform API those columns). InsertAsync is ONE transaction
// (connection lock, then the revision row, then the job row): the revision must be the connection's Draft (or, with no Draft, its Active) revision and must have a details row; the filtered
// unique index allows ONE open job per connection (a second request is a conflict); per-user (10 per rolling minute) and per-tenant (30 per rolling minute) limits are 429. Every statement
// filters by the caller's tenant IN SQL, so a foreign connection or job is absent exactly like a missing one. Parameterized SQL only.
// build-project-connections-b (SE-B01(1), SE-B03(1), SE-B07; slice B3a): IQueryTestJobStore on the same table. A QueryTest job is inserted with its payload row in ONE transaction, only on the
// connection's ACTIVE revision (never the Draft preference of InsertAsync), under the existing per-minute limits plus 20 per user and 100 per tenant per rolling hour counted from this table; the
// read returns the stored result only while the database clock is before ResultPurgeAfter (SE-B04).

using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Inserts and reads relational job rows.</summary>
public sealed class SqlRelationalJobStore : IRelationalJobStore, IQueryTestJobStore
{
    /// <summary>Requests one user may make per rolling minute.</summary>
    public const int PerUserPerMinute = 10;

    /// <summary>Requests one tenant may make per rolling minute.</summary>
    public const int PerTenantPerMinute = 30;

    private const string Columns = "JobId, ConnectionId, RevisionId, JobKind, Status, RequestedBy, OutcomeCode, WarningCodes, ElapsedMs, ObjectCount, ColumnCount, Truncated, ProposalJson";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlRelationalJobStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction, lock order connection, revision, job):
    /// 1. Lock the connection row in the tenant: missing is not-found; archived and non-relational are conflicts.
    /// 2. Resolve the revision (the named one, else the Draft, else the Active one) with its details row; none is a conflict.
    /// 3. Rolling-minute limits per user and per tenant (429 TEST_RATE_LIMITED).
    /// 4. Insert the Pending row (ids and kind only). The one-open-job index turns a second open job into a conflict.
    /// </remarks>
    public Task<RelationalJobRow> InsertAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, string kind, Guid jobId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(
            _connectionString,
            async (connection, transaction) =>
            {
                await using (var lockConnection = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT CASE WHEN c.ArchivedAt IS NULL THEN 0 ELSE 1 END, d.EngineType
                      FROM connectors.Connections c WITH (UPDLOCK, HOLDLOCK)
                      INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
                      WHERE c.ConnectionId = @C AND c.TenantId = @T;",
                    ("@C", connectionId), ("@T", tenantId)))
                await using (var reader = await lockConnection.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw new AgentCatalogNotFoundException();
                    }

                    if (reader.GetInt32(0) == 1)
                    {
                        throw new AgentCatalogConflictException("The connection is archived.");
                    }

                    if (!string.Equals(reader.GetString(1), "Relational", StringComparison.Ordinal))
                    {
                        throw new AgentCatalogConflictException("NOT_RELATIONAL", "This connection is not a SQL Server connection.");
                    }
                }

                Guid? revision;
                await using (var find = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT TOP (1) r.RevisionId FROM connectors.ConnectionRevisions r
                      INNER JOIN connectors.RelationalConnectionDetails d ON d.RevisionId = r.RevisionId AND d.ConnectionId = r.ConnectionId AND d.TenantId = r.TenantId
                      WHERE r.ConnectionId = @C AND r.TenantId = @T AND r.Status IN (N'Draft', N'Active') AND (@R IS NULL OR r.RevisionId = @R)
                      ORDER BY CASE r.Status WHEN N'Draft' THEN 0 ELSE 1 END;",
                    ("@C", connectionId), ("@T", tenantId), ("@R", revisionId)))
                {
                    revision = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
                }

                if (revision is null)
                {
                    throw revisionId is null
                        ? new AgentCatalogConflictException("NO_DETAILS", "Save the connection details first.")
                        : new AgentCatalogNotFoundException();
                }

                if (await CountAsync(connection, transaction, "TenantId = @T AND RequestedBy = @U", cancellationToken, ("@T", tenantId), ("@U", userId)).ConfigureAwait(false) >= PerUserPerMinute
                    || await CountAsync(connection, transaction, "TenantId = @T", cancellationToken, ("@T", tenantId)).ConfigureAwait(false) >= PerTenantPerMinute)
                {
                    throw new ConnectorRateLimitedException("TEST_RATE_LIMITED");
                }

                await using (var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind)
                      VALUES (@J, @T, @C, @R, @U, @K);",
                    ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@R", revision.Value), ("@U", userId), ("@K", kind)))
                {
                    await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                return new RelationalJobRow(jobId, connectionId, revision.Value, kind, "Pending", userId, null, null, null, null, null, null, null);
            },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered SELECT by job and connection restricted to the wizard's own kinds, Test and Introspection (a job of another tenant or another connection, and a QueryTest job id, are no row: the same 404, so the wizard route never reveals a query test's status or outcome); map the first row.</remarks>
    public async Task<RelationalJobRow?> ReadAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null, $"SELECT {Columns} FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J AND ConnectionId = @C AND TenantId = @T AND JobKind IN (N'Test', N'Introspection');",
            ("@J", jobId), ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new RelationalJobRow(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetInt32(10), reader.IsDBNull(11) ? null : reader.GetBoolean(11), reader.IsDBNull(12) ? null : reader.GetString(12));
    }

    /// <summary>QueryTest jobs one user may have requested per rolling hour (SE-B03).</summary>
    public const int QueryTestsPerUserPerHour = 20;

    /// <summary>QueryTest jobs one tenant may have requested per rolling hour (SE-B03).</summary>
    public const int QueryTestsPerTenantPerHour = 100;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: on one plain connection (no transaction, no lock), the same counts the insert makes: the per-minute counts per user and per tenant (TEST_RATE_LIMITED), then the rolling-hour counts of QueryTest
    /// jobs per user and per tenant (QUERY_TEST_RATE_LIMITED); a limit that is reached returns its code, otherwise null. ADVISORY only: the insert repeats the counts under the connection lock and stays the authority.
    /// </remarks>
    public async Task<string?> CheckLimitsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        if (await CountAsync(connection, null, "TenantId = @T AND RequestedBy = @U", cancellationToken, ("@T", tenantId), ("@U", userId)).ConfigureAwait(false) >= PerUserPerMinute
            || await CountAsync(connection, null, "TenantId = @T", cancellationToken, ("@T", tenantId)).ConfigureAwait(false) >= PerTenantPerMinute)
        {
            return "TEST_RATE_LIMITED";
        }

        return await CountQueryTestsLastHourAsync(connection, null, "TenantId = @T AND RequestedBy = @U", cancellationToken, ("@T", tenantId), ("@U", userId)).ConfigureAwait(false) >= QueryTestsPerUserPerHour
            || await CountQueryTestsLastHourAsync(connection, null, "TenantId = @T", cancellationToken, ("@T", tenantId)).ConfigureAwait(false) >= QueryTestsPerTenantPerHour
            ? "QUERY_TEST_RATE_LIMITED"
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction, lock order connection, revision, job, payload):
    /// 1. Lock the connection row in the tenant: missing is not-found; archived, non-relational, a definition the connection does not own and a connection with no Active revision are conflicts with codes
    ///    (CONNECTION_ARCHIVED, NOT_RELATIONAL, DEFINITION_NOT_OWNED, CONNECTION_NOT_ACTIVE). The job names the ACTIVE revision only, never the Draft (SE-B01); it must have a details row (NO_DETAILS)
    ///    and be the revision the audit record named (else CONNECTION_CHANGED).
    /// 2. Counted from the job table, inside this transaction: the existing per-minute limits (TEST_RATE_LIMITED), then 20 QueryTest jobs per user and 100 per tenant per rolling hour (QUERY_TEST_RATE_LIMITED, SE-B03).
    /// 3. Insert the Pending job row and then the payload row (a payload can only exist for a QueryTest job). The one-open-job index turns a second open job into a conflict.
    /// </remarks>
    public Task InsertAsync(Guid tenantId, Guid userId, Guid connectionId, Guid expectedRevisionId, Guid jobId, QueryTestPayloadToStore payload, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(
            _connectionString,
            async (connection, transaction) =>
            {
                Guid? active;
                await using (var lockConnection = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT CASE WHEN c.ArchivedAt IS NULL THEN 0 ELSE 1 END, d.EngineType, d.OwnerConnectionId, c.ActiveRevisionId
                      FROM connectors.Connections c WITH (UPDLOCK, HOLDLOCK)
                      INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
                      WHERE c.ConnectionId = @C AND c.TenantId = @T;",
                    ("@C", connectionId), ("@T", tenantId)))
                await using (var reader = await lockConnection.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw new AgentCatalogNotFoundException();
                    }

                    if (reader.GetInt32(0) == 1)
                    {
                        throw new AgentCatalogConflictException("CONNECTION_ARCHIVED", "The connection is archived.");
                    }

                    if (!string.Equals(reader.GetString(1), "Relational", StringComparison.Ordinal))
                    {
                        throw new AgentCatalogConflictException("NOT_RELATIONAL", "This connection is not a SQL Server connection.");
                    }

                    if (reader.IsDBNull(2) || reader.GetGuid(2) != connectionId)
                    {
                        throw new AgentCatalogConflictException("DEFINITION_NOT_OWNED", "This connection uses a shared definition that the wizard did not create: edit it through the definition routes.");
                    }

                    active = reader.IsDBNull(3) ? null : reader.GetGuid(3);
                }

                if (active is null)
                {
                    throw new AgentCatalogConflictException("CONNECTION_NOT_ACTIVE", "Query tests run after the connection is approved.");
                }

                if (active.Value != expectedRevisionId)
                {
                    throw new AgentCatalogConflictException("CONNECTION_CHANGED", "The connection changed while the test was requested; try again.");
                }

                await using (var details = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT COUNT(*) FROM connectors.ConnectionRevisions r
                      INNER JOIN connectors.RelationalConnectionDetails d ON d.RevisionId = r.RevisionId AND d.ConnectionId = r.ConnectionId AND d.TenantId = r.TenantId
                      WHERE r.RevisionId = @R AND r.ConnectionId = @C AND r.TenantId = @T AND r.Status = N'Active';",
                    ("@R", active.Value), ("@C", connectionId), ("@T", tenantId)))
                {
                    if ((int)(await details.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0) == 0)
                    {
                        throw new AgentCatalogConflictException("NO_DETAILS", "Save the connection details first.");
                    }
                }

                if (await CountAsync(connection, transaction, "TenantId = @T AND RequestedBy = @U", cancellationToken, ("@T", tenantId), ("@U", userId)).ConfigureAwait(false) >= PerUserPerMinute
                    || await CountAsync(connection, transaction, "TenantId = @T", cancellationToken, ("@T", tenantId)).ConfigureAwait(false) >= PerTenantPerMinute)
                {
                    throw new ConnectorRateLimitedException("TEST_RATE_LIMITED");
                }

                if (await CountQueryTestsLastHourAsync(connection, transaction, "TenantId = @T AND RequestedBy = @U", cancellationToken, ("@T", tenantId), ("@U", userId)).ConfigureAwait(false) >= QueryTestsPerUserPerHour
                    || await CountQueryTestsLastHourAsync(connection, transaction, "TenantId = @T", cancellationToken, ("@T", tenantId)).ConfigureAwait(false) >= QueryTestsPerTenantPerHour)
                {
                    throw new ConnectorRateLimitedException("QUERY_TEST_RATE_LIMITED");
                }

                await using (var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind)
                      VALUES (@J, @T, @C, @R, @U, N'QueryTest');",
                    ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@R", active.Value), ("@U", userId)))
                {
                    await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                await using (var body = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO connectors.RelationalQueryTestPayloads (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, SampleValuesJson)
                      VALUES (@J, @T, @Q, @H, @P, @S);",
                    ("@J", jobId), ("@T", tenantId), ("@Q", payload.QueryText), ("@H", payload.QueryTextSha256), ("@P", payload.ParametersJson), ("@S", payload.SampleValuesJson)))
                {
                    await body.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                return true;
            },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: one tenant-filtered SELECT by job, connection, tenant and kind QueryTest joined to the payload; the result text is returned only while the DATABASE clock is before ResultPurgeAfter (so a
    /// stopped purge cannot leave rows readable, SE-B04); Expired is true once the time has passed. The sample values and the query text are never selected.
    /// </remarks>
    async Task<QueryTestJobRead?> IQueryTestJobStore.ReadAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT j.JobId, j.RequestedBy, j.Status, j.OutcomeCode, j.ElapsedMs,
                     CASE WHEN p.ResultPurgeAfter IS NULL OR SYSUTCDATETIME() < p.ResultPurgeAfter THEN p.ResultJson ELSE NULL END,
                     CASE WHEN p.ResultPurgeAfter IS NOT NULL AND SYSUTCDATETIME() >= p.ResultPurgeAfter THEN 1 ELSE 0 END
              FROM connectors.RelationalIntrospectionJobs j
              LEFT JOIN connectors.RelationalQueryTestPayloads p ON p.JobId = j.JobId AND p.TenantId = j.TenantId
              WHERE j.JobId = @J AND j.ConnectionId = @C AND j.TenantId = @T AND j.JobKind = N'QueryTest';",
            ("@J", jobId), ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new QueryTestJobRead(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt32(4),
            reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetInt32(6) == 1);
    }

    /// <summary>Counts the QueryTest job rows requested in the last hour that match a filter.</summary>
    private static async Task<int> CountQueryTestsLastHourAsync(SqlConnection connection, SqlTransaction? transaction, string filter, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, $"SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE {filter} AND JobKind = N'QueryTest' AND RequestedAt > DATEADD(HOUR, -1, SYSUTCDATETIME());", parameters);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
    }

    /// <summary>Counts the job rows requested in the last minute that match a filter.</summary>
    private static async Task<int> CountAsync(SqlConnection connection, SqlTransaction? transaction, string filter, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, $"SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE {filter} AND RequestedAt > DATEADD(MINUTE, -1, SYSUTCDATETIME());", parameters);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
    }
}
