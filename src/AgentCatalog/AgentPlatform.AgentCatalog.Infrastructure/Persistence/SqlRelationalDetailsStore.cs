// File: SqlRelationalDetailsStore.cs
// SQL Server persistence of a relational connection's DETAILS in the platform database (build-connection-wizard part B; connection-wizard.md 5.6.4, controls W38 and W39) over
// connectors.RelationalConnectionDetails (migrations 0052 and 0055). Every statement filters by the caller's tenant IN SQL, so a foreign connection or revision is absent exactly like a
// missing one. There is no secret column of any kind. WriteDraftAsync is ONE transaction that locks in the order the migrations document (connection row, then revision row, then details row):
// it finds the connection's single Draft revision, touches the revision (the caller becomes its author, and the revision trigger records them as a contributor and supersedes a pending
// submission: a save of the details is a contributor save), then updates or inserts the details row. The details trigger refuses a write to a revision that is no longer a Draft. Parameterized SQL only.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads and writes relational connection details.</summary>
public sealed class SqlRelationalDetailsStore : IRelationalDetailsStore
{
    private const string Select = @"
SELECT d.ServerName, d.Port, d.DatabaseName, d.EncryptMode, d.TrustServerCertificate, d.ReadIntent, d.CostGuardMode, d.CostGuardLimit
FROM connectors.RelationalConnectionDetails d
WHERE d.TenantId = @T AND d.ConnectionId = @C AND d.RevisionId = @R;";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlRelationalDetailsStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>Steps: open the platform database and read the status and credential pointer of the revision (tenant filtered, connection not archived); no row is null.</remarks>
    public async Task<RelationalRevisionPointer?> ReadPointerAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT r.Status, r.CredentialTargetType, r.CredentialScopeName FROM connectors.ConnectionRevisions r
              JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
              WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.RevisionId = @R AND c.ArchivedAt IS NULL;",
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new RelationalRevisionPointer(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: open the platform database and read the one details row by tenant, connection and revision; no row is null.</remarks>
    public async Task<RelationalDetailsRecord?> ReadAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadInAsync(connection, null, tenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the details of a revision on an open connection (and optional transaction), used by the approval bundle too.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details, or null.</returns>
    internal static async Task<RelationalDetailsRecord?> ReadInAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, Select, ("@T", tenantId), ("@C", connectionId), ("@R", revisionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new RelationalDetailsRecord(
                reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction, lock order connection, revision, details):
    /// 1. Lock the connection row in the tenant (UPDLOCK, HOLDLOCK): missing is not-found, archived and non-relational are conflicts.
    /// 2. Find the single Draft revision (none is a conflict NO_DRAFT_REVISION); refuse with JOB_OPEN while a Pending or Running relational job exists on the connection (WB-F01(c)); then touch it (author and time), which records the contributor and supersedes a Pending submission.
    /// 3. Update the details row, or insert it when the revision has none yet.
    /// </remarks>
    public Task<Guid> WriteDraftAsync(Guid tenantId, Guid userId, Guid connectionId, RelationalDetailsRecord details, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(
            _connectionString,
            async (connection, transaction) =>
            {
                await WriteInAsync(connection, transaction, tenantId, userId, connectionId, details, cancellationToken).ConfigureAwait(false);
                return await FindDraftAsync(connection, transaction, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogConflictException("NO_DRAFT_REVISION", "The connection has no Draft revision.");
            },
            cancellationToken);

    /// <summary>Locks the connection, touches its Draft revision and upserts the details row on an open transaction (also used by the wizard save).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The caller.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="details">The validated details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    internal static async Task WriteInAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid userId, Guid connectionId, RelationalDetailsRecord details, CancellationToken cancellationToken)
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

        var revisionId = await FindDraftAsync(connection, transaction, connectionId, cancellationToken).ConfigureAwait(false)
            ?? throw new AgentCatalogConflictException("NO_DRAFT_REVISION", "The connection has no Draft revision.");
        // WB-F01(c): the details of a Draft cannot be rewritten while a relational Test or Discover job is open on the connection (the job insert takes the same connection lock, so the two
        // serialise; the trigger TR_RelationalConnectionDetails_NoChangeWhileJobOpen is the database-side backstop).
        await EnsureNoOpenJobAsync(connection, transaction, connectionId, cancellationToken).ConfigureAwait(false);
        await Exec(
            connection, transaction, "UPDATE connectors.ConnectionRevisions SET AuthoredBy = @U, AuthoredAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Draft';",
            cancellationToken, ("@U", userId), ("@R", revisionId)).ConfigureAwait(false);
        await UpsertAsync(connection, transaction, tenantId, connectionId, revisionId, details, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Refuses (409 JOB_OPEN) while a Pending or Running relational Test or Discover job exists on the connection (WB-F01(c)); the caller holds the connection lock the job insert also takes.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AgentCatalogConflictException">JOB_OPEN: a job is open.</exception>
    internal static async Task EnsureNoOpenJobAsync(SqlConnection connection, SqlTransaction transaction, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var open = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT 1 FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C AND Status IN (N'Pending', N'Running');",
            ("@C", connectionId));
        if (await open.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new AgentCatalogConflictException("JOB_OPEN", "A Test or Discover is running on this connection. Wait for it to finish, then save the details.");
        }
    }

    /// <summary>Updates the details row of a revision, or inserts it when none exists (the caller holds the connection lock).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="details">The details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    internal static async Task UpsertAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, Guid revisionId, RelationalDetailsRecord details, CancellationToken cancellationToken)
    {
        var parameters = new (string Name, object? Value)[]
        {
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@S", details.Server), ("@P", details.Port), ("@D", details.Database), ("@E", details.EncryptMode),
            ("@X", details.TrustServerCertificate), ("@I", details.ReadIntent), ("@G", details.CostGuardMode), ("@L", details.CostGuardLimit),
        };
        int updated;
        await using (var update = SqlCatalogSupport.Command(
            connection, transaction,
            @"UPDATE connectors.RelationalConnectionDetails
              SET ServerName = @S, Port = @P, DatabaseName = @D, EncryptMode = @E, TrustServerCertificate = @X, ReadIntent = @I, CostGuardMode = @G, CostGuardLimit = @L
              WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R;",
            parameters))
        {
            updated = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (updated == 0)
        {
            await Exec(
                connection, transaction,
                @"INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode, TrustServerCertificate, ReadIntent, CostGuardMode, CostGuardLimit)
                  VALUES (@T, @C, @R, @S, @P, @D, @E, @X, @I, @G, @L);",
                cancellationToken, parameters).ConfigureAwait(false);
        }
    }

    /// <summary>Finds the connection's single Draft revision.</summary>
    private static async Task<Guid?> FindDraftAsync(SqlConnection connection, SqlTransaction transaction, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, "SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connectionId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <summary>Runs one non-query statement in the transaction.</summary>
    private static async Task Exec(SqlConnection connection, SqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, sql, parameters);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
