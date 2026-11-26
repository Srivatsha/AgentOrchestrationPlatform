// File: SqlConnectionStore.cs
// SQL Server persistence for connections, their revisions and connection tests (connectors.Connections, ConnectionRevisions,
// ConnectionTests; build-connector-framework, D4, D11). Every statement filters by the caller's tenant, so a foreign id is absent exactly
// like a missing one (C2). Writes lock the Connections row first (UPDLOCK, HOLDLOCK) and then touch revisions in the order the migration
// documents: supersede the old Active revision, activate the new one, move ActiveRevisionId. Activation compares the row version under the
// lock and runs the caller's validation over the locked draft (C5, C18); the SQL triggers repeat author != activator and immutability.
// The test request only inserts a Pending row of ids: this store never reaches a data source (C27). Parameterized SQL only.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Connection persistence over SQL Server.</summary>
public sealed class SqlConnectionStore : IConnectionStore
{
    internal const string RevisionSelect = @"
        SELECT r.RevisionId, r.ConnectionId, r.RevisionNumber, r.Status, r.BaseUrl, r.ParametersJson, r.CredentialTargetType, r.CredentialScopeName,
               r.MaxRecordsPerCall, r.AuthoredBy, r.AuthoredAt, r.ActivatedBy, r.ActivatedAt, r.[RowVersion]
        FROM connectors.ConnectionRevisions r ";

    private const int MaxTestsPerMinute = 10;

    /// <summary>build-connection-wizard W11: the most tests one requesting user may start in a rolling 10 minutes.</summary>
    private const int MaxTestsPerUserPerTenMinutes = 10;

    /// <summary>build-connection-wizard W11: the most tests one connection may receive in a rolling hour.</summary>
    private const int MaxTestsPerConnectionPerHour = 20;
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlConnectionStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConnectionSummary>> ListAsync(Guid tenantId, Guid? definitionId, bool includeArchived, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var where = (includeArchived ? string.Empty : " AND c.ArchivedAt IS NULL") + (definitionId is null ? string.Empty : " AND c.DefinitionId = @D");
        var parameters = definitionId is null ? new[] { ("@T", (object?)tenantId) } : new[] { ("@T", (object?)tenantId), ("@D", (object?)definitionId) };
        return await ReadSummariesAsync(connection, where, cancellationToken, parameters).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ConnectionDetail?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var summary = (await ReadSummariesAsync(connection, " AND c.ConnectionId = @C", cancellationToken, ("@T", tenantId), ("@C", connectionId)).ConfigureAwait(false)).FirstOrDefault();
        if (summary is null)
        {
            return null;
        }

        var revisions = new List<ConnectionRevisionRecord>();
        await using var command = SqlCatalogSupport.Command(
            connection, null, RevisionSelect + "WHERE r.ConnectionId = @C AND r.TenantId = @T ORDER BY r.RevisionNumber DESC;", ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            revisions.Add(MapRevision(reader));
        }

        return new ConnectionDetail(summary, revisions);
    }

    /// <inheritdoc />
    public async Task<ConnectionRevisionRecord?> FindRevisionAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadRevisionAsync(connection, null, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DefinitionVersionRecord?> FindSchemaVersionAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            SqlConnectorDefinitionStore.ConnectorVersionSelect
            + "WHERE v.DefinitionId = @D AND v.TenantId = @T AND d.ArchivedAt IS NULL AND v.Status <> N'Archived' ORDER BY v.VersionNumber DESC;",
            ("@D", definitionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? SqlConnectorDefinitionStore.MapVersion(reader) : null;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. One parameterised statement: the pair is on the platform list (registry.AllowedCredentialScopes) OR the CALLER'S tenant has registered it (security.TenantCredentialScopes,
    ///    keyed by tenant id: another tenant's row never matches).
    /// 2. The tenant id comes from the validated token through the callers; it is never a request value.
    /// </remarks>
    public async Task<bool> IsScopeAllowedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT CASE WHEN EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @T AND ScopeName = @S)
                           OR EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @T AND ScopeName = @S)
                          THEN 1 ELSE 0 END;",
            ("@T", targetType), ("@S", scopeName), ("@Tenant", tenantId));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require the definition in the caller's tenant and not archived (same not-found otherwise).
    /// 2. Insert the connection (name unique per tenant: a taken name is a conflict) and its revision 1 as a Draft by the caller.
    /// </remarks>
    public Task<ConnectionCreated> InsertAsync(Guid tenantId, Guid userId, Guid definitionId, string name, string description, ConnectionRevisionContent content, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using (var check = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT 1 FROM connectors.ConnectorDefinitions WITH (HOLDLOCK) WHERE DefinitionId = @D AND TenantId = @T AND ArchivedAt IS NULL;",
                ("@D", definitionId), ("@T", tenantId)))
            {
                _ = await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            }

            var connectionId = Guid.NewGuid();
            var revisionId = Guid.NewGuid();
            await using (var insert = SqlCatalogSupport.Command(
                connection, transaction,
                "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, Description, CreatedBy) VALUES (@C, @T, @D, @N, @Ds, @U);",
                ("@C", connectionId), ("@T", tenantId), ("@D", definitionId), ("@N", name), ("@Ds", description), ("@U", userId)))
            {
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InsertRevisionAsync(connection, transaction, tenantId, connectionId, revisionId, 1, userId, content, cancellationToken).ConfigureAwait(false);
            return new ConnectionCreated(connectionId, revisionId);
        }, cancellationToken);

    /// <inheritdoc />
    public Task UpdateDetailsAsync(Guid tenantId, Guid connectionId, string name, string description, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: true, cancellationToken).ConfigureAwait(false);
            await using var update = SqlCatalogSupport.Command(
                connection, transaction, "UPDATE connectors.Connections SET Name = @N, Description = @Ds WHERE ConnectionId = @C;",
                ("@N", name), ("@Ds", description), ("@C", connectionId));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task<Guid> SaveDraftRevisionAsync(Guid tenantId, Guid connectionId, Guid userId, ConnectionRevisionContent content, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: true, cancellationToken).ConfigureAwait(false);
            Guid? draftId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction, "SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connectionId)))
            {
                draftId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
            }

            if (draftId is { } existing)
            {
                await using var update = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"UPDATE connectors.ConnectionRevisions
                      SET BaseUrl = @B, ParametersJson = @P, CredentialTargetType = @CT, CredentialScopeName = @CS, MaxRecordsPerCall = @M, AuthoredBy = @U, AuthoredAt = SYSUTCDATETIME()
                      WHERE RevisionId = @R AND Status = N'Draft';",
                    ("@B", content.BaseUrl), ("@P", content.ParametersJson ?? "{}"), ("@CT", content.CredentialTargetType), ("@CS", content.CredentialScopeName),
                    ("@M", content.MaxRecordsPerCall ?? 1000), ("@U", userId), ("@R", existing));
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return existing;
            }

            int next;
            await using (var number = SqlCatalogSupport.Command(
                connection, transaction, "SELECT ISNULL(MAX(RevisionNumber), 0) + 1 FROM connectors.ConnectionRevisions WHERE ConnectionId = @C;", ("@C", connectionId)))
            {
                next = Convert.ToInt32(await number.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            }

            var revisionId = Guid.NewGuid();
            await InsertRevisionAsync(connection, transaction, tenantId, connectionId, revisionId, next, userId, content, cancellationToken).ConfigureAwait(false);
            return revisionId;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the Connections row of the revision's connection (UPDLOCK, HOLDLOCK) in the caller's tenant; missing is not-found, archived is a conflict.
    /// 2. Reload the revision under the lock; only a Draft can be activated. A stale row version is a conflict and nothing changes.
    /// 3. Run the caller's validation over the locked content (content re-validated, author refused).
    /// 4. Supersede the previous Active revision, activate this one (activator, time), and move ActiveRevisionId, in this transaction.
    /// </remarks>
    public Task ActivateRevisionAsync(Guid tenantId, Guid revisionId, Guid userId, byte[] expectedRowVersion, Action<ConnectionRevisionRecord> validate, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            Guid connectionId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction, "SELECT ConnectionId FROM connectors.ConnectionRevisions WHERE RevisionId = @R AND TenantId = @T;", ("@R", revisionId), ("@T", tenantId)))
            {
                connectionId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid? ?? throw new AgentCatalogNotFoundException();
            }

            var activeRevisionId = await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: true, cancellationToken).ConfigureAwait(false);
            var revision = await ReadRevisionAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            if (!string.Equals(revision.Status, "Draft", StringComparison.Ordinal))
            {
                throw new AgentCatalogConflictException("This revision is not a draft.");
            }

            if (!SqlCatalogSupport.RowVersionMatches(revision.RowVersion, expectedRowVersion))
            {
                throw new AgentCatalogConflictException(SqlCatalogSupport.StaleVersionMessage);
            }

            validate(revision);

            if (activeRevisionId is { } previous)
            {
                await using var supersede = SqlCatalogSupport.Command(
                    connection, transaction, "UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @P AND Status = N'Active';", ("@P", previous));
                await supersede.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var activate = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Draft';",
                ("@U", userId), ("@R", revisionId)))
            {
                if (await activate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    throw new AgentCatalogConflictException("This revision is not a draft.");
                }
            }

            await using var pointer = SqlCatalogSupport.Command(
                connection, transaction, "UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revisionId), ("@C", connectionId));
            await pointer.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task DiscardDraftAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: false, cancellationToken).ConfigureAwait(false);
            await using var discard = SqlCatalogSupport.Command(
                connection, transaction, "UPDATE connectors.ConnectionRevisions SET Status = N'Discarded' WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connectionId));
            if (await discard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                throw new AgentCatalogNotFoundException();
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task ArchiveAsync(Guid tenantId, Guid connectionId, Guid userId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: false, cancellationToken).ConfigureAwait(false);
            await using var archive = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C AND ArchivedAt IS NULL;", ("@U", userId), ("@C", connectionId));
            await archive.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the connection (tenant filtered; archived is a conflict). Resolve the revision to test: the one named (Draft or Active only), else the Active one, else the Draft.
    /// 2. An open (Pending or Running) test of this connection is a conflict (409). Then take a tenant-scoped applock held to commit, so the count below and the insert
    ///    below are one step per tenant; more than 10 requests of this tenant in the last minute is rate-limited (429) (S12: parallel requests on different connections
    ///    can no longer all read the same count).
    /// 3. Insert the Pending row: ids and the requester only. The Runner claims it (part 2).
    /// </remarks>
    public Task<ConnectionTestRecord> InsertTestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, CancellationToken cancellationToken) =>
        InsertTestAsync(tenantId, userId, connectionId, revisionId, ConnectionTestSpec.Reachability, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps: as the method above, and, under the same tenant applock: no more than 10 tests by this REQUESTING USER in the last 10 minutes and no more than 20 of this CONNECTION in
    /// the last hour (429 with code TEST_RATE_LIMITED, build-connection-wizard W11); the Pending row carries the kind, method and path (nothing else from the request).
    /// </remarks>
    public Task<ConnectionTestRecord> InsertTestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, ConnectionTestSpec spec, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var activeRevisionId = await LockConnectionAsync(connection, transaction, tenantId, connectionId, requireActive: true, cancellationToken).ConfigureAwait(false);
            Guid target;
            if (revisionId is { } named)
            {
                await using var status = SqlCatalogSupport.Command(
                    connection, transaction, "SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @R AND ConnectionId = @C AND TenantId = @T;",
                    ("@R", named), ("@C", connectionId), ("@T", tenantId));
                var text = await status.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string ?? throw new AgentCatalogNotFoundException();
                if (text is not ("Draft" or "Active"))
                {
                    throw new AgentCatalogValidationException("REVISION_NOT_TESTABLE", "Only a Draft or Active revision can be tested.");
                }

                target = named;
            }
            else if (activeRevisionId is { } active)
            {
                target = active;
            }
            else
            {
                await using var draft = SqlCatalogSupport.Command(
                    connection, transaction, "SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND Status = N'Draft';", ("@C", connectionId));
                target = await draft.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid? ?? throw new AgentCatalogNotFoundException();
            }

            await using (var open = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM connectors.ConnectionTests WHERE ConnectionId = @C AND Status IN (N'Pending', N'Running')) THEN 1 ELSE 0 END;", ("@C", connectionId)))
            {
                if (Convert.ToInt32(await open.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1)
                {
                    throw new AgentCatalogConflictException("A test of this connection is already waiting or running.");
                }
            }

            await using (var applock = SqlCatalogSupport.Command(
                connection, transaction,
                "DECLARE @rc int; EXEC @rc = sp_getapplock @Resource = @L, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000; IF @rc < 0 THROW 50002, 'Connection test rate lock not acquired.', 1;",
                ("@L", "connection-test-rate:" + tenantId.ToString("D"))))
            {
                await applock.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var rate = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TenantId = @T AND RequestedAt > DATEADD(MINUTE, -1, SYSUTCDATETIME());", ("@T", tenantId)))
            {
                if (Convert.ToInt32(await rate.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) >= MaxTestsPerMinute)
                {
                    throw new ConnectorRateLimitedException();
                }
            }

            await using (var perUser = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT COUNT(*) FROM connectors.ConnectionTests WHERE RequestedBy = @U AND RequestedAt > DATEADD(MINUTE, -10, SYSUTCDATETIME());", ("@U", userId)))
            {
                if (Convert.ToInt32(await perUser.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) >= MaxTestsPerUserPerTenMinutes)
                {
                    throw new ConnectorRateLimitedException("TEST_RATE_LIMITED");
                }
            }

            await using (var perConnection = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C AND RequestedAt > DATEADD(HOUR, -1, SYSUTCDATETIME());", ("@C", connectionId)))
            {
                if (Convert.ToInt32(await perConnection.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) >= MaxTestsPerConnectionPerHour)
                {
                    throw new ConnectorRateLimitedException("TEST_RATE_LIMITED");
                }
            }

            var testId = spec.TestId ?? Guid.NewGuid();
            await using (var insert = SqlCatalogSupport.Command(
                connection, transaction,
                "INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy, Kind, RequestMethod, RequestPath) VALUES (@I, @T, @C, @R, @U, @K, @M, @P);",
                ("@I", testId), ("@T", tenantId), ("@C", connectionId), ("@R", target), ("@U", userId), ("@K", spec.Kind), ("@M", spec.Method), ("@P", spec.Path)))
            {
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return await ReadTestAsync(connection, transaction, tenantId, connectionId, testId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        }, cancellationToken);

    /// <inheritdoc />
    public async Task DeletePendingTestAsync(Guid tenantId, Guid testId, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
            await using var command = SqlCatalogSupport.Command(
                connection, null, "DELETE FROM connectors.ConnectionTests WHERE TestId = @I AND TenantId = @T AND Status = N'Pending';", ("@I", testId), ("@T", tenantId));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException)
        {
            // Best effort: the caller is already failing; a row the Runner claimed meanwhile is left to complete (and to audit its own delivery).
        }
    }

    /// <inheritdoc />
    public async Task<ConnectionTestRecord?> FindTestAsync(Guid tenantId, Guid connectionId, Guid testId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadTestAsync(connection, null, tenantId, connectionId, testId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Locks the connection row in the tenant and returns its ActiveRevisionId; not-found when absent, conflict when archived and an active one is required.</summary>
    private static async Task<Guid?> LockConnectionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, bool requireActive, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT ActiveRevisionId, CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END FROM connectors.Connections WITH (UPDLOCK, HOLDLOCK) WHERE ConnectionId = @C AND TenantId = @T;",
            ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new AgentCatalogNotFoundException();
        }

        var active = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0);
        if (requireActive && reader.GetInt32(1) == 1)
        {
            throw new AgentCatalogConflictException("The connection is archived.");
        }

        return active;
    }

    /// <summary>Inserts a Draft revision row.</summary>
    private static async Task InsertRevisionAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, Guid revisionId, int number, Guid userId, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        await using var insert = SqlCatalogSupport.Command(
            connection, transaction,
            @"INSERT INTO connectors.ConnectionRevisions
                (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy)
              VALUES (@R, @C, @T, @N, N'Draft', @B, @P, @CT, @CS, @M, @U);",
            ("@R", revisionId), ("@C", connectionId), ("@T", tenantId), ("@N", number), ("@B", content.BaseUrl), ("@P", content.ParametersJson ?? "{}"),
            ("@CT", content.CredentialTargetType), ("@CS", content.CredentialScopeName), ("@M", content.MaxRecordsPerCall ?? 1000), ("@U", userId));
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one revision in the tenant.</summary>
    internal static async Task<ConnectionRevisionRecord?> ReadRevisionAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, RevisionSelect + "WHERE r.RevisionId = @R AND r.TenantId = @T;", ("@R", revisionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapRevision(reader) : null;
    }

    /// <summary>Maps one row of <see cref="RevisionSelect"/>.</summary>
    internal static ConnectionRevisionRecord MapRevision(SqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetInt32(8), reader.GetGuid(9), reader.GetDateTime(10),
        reader.IsDBNull(11) ? null : reader.GetGuid(11), reader.IsDBNull(12) ? null : reader.GetDateTime(12), SqlConnectorSupport.Token(reader, 13));

    /// <summary>Reads one test of the connection in the tenant.</summary>
    private static async Task<ConnectionTestRecord?> ReadTestAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, Guid testId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT TestId, ConnectionId, RevisionId, Status, RequestedAt, CompletedAt, ResultCode, HttpStatus, ElapsedMs, Kind, CredentialMode, PreviewJson, ProposalJson
              FROM connectors.ConnectionTests WHERE TestId = @I AND ConnectionId = @C AND TenantId = @T;",
            ("@I", testId), ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new ConnectionTestRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11), null, reader.IsDBNull(12) ? null : reader.GetString(12),
                SameOriginOf(reader.GetString(9), reader.IsDBNull(11) ? null : reader.GetString(11)))
            : null;
    }

    /// <summary>Reads sameOrigin out of a BrowserOpen test's stored PreviewJson ({"sameOrigin":true|false}); null for any other kind or an unreadable value.</summary>
    /// <param name="kind">The test kind.</param>
    /// <param name="previewJson">The stored PreviewJson, or null.</param>
    /// <returns>The flag, or null.</returns>
    /// <remarks>Steps: only the BrowserOpen kind is read; parse the JSON object and take a boolean sameOrigin member; anything else is null.</remarks>
    private static bool? SameOriginOf(string kind, string? previewJson)
    {
        if (!string.Equals(kind, "BrowserOpen", StringComparison.Ordinal) || previewJson is null)
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(previewJson);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && document.RootElement.TryGetProperty("sameOrigin", out var flag)
                && flag.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? flag.ValueKind == System.Text.Json.JsonValueKind.True
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads connection summaries matching a constant WHERE fragment (the tenant filter is always applied).</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="extraWhere">A constant SQL fragment starting with AND (never caller text).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="parameters">The parameters of the statement.</param>
    /// <returns>The summaries ordered by name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. One statement joins the definition (engine, provider, owner), picks the connection's newest Active-else-Draft revision, its relational details when present, and counts the
    ///    non-archived tools whose versions are pinned to the connection (tenant filtered on the tool).
    ///    The same revision supplies the credential target type and scope name (build-browser-connection-wizard A6: pointers only, additive on the summary).
    /// 2. In code: the type key comes from engine and provider; the target is the base URL's host (port only when not the scheme default) or server[:port]/database. Nothing else of the URL or details is shown.
    /// </remarks>
    private static async Task<IReadOnlyList<ConnectionSummary>> ReadSummariesAsync(
        SqlConnection connection, string extraWhere, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        // The statement is read-only and idempotent: a deadlock victim (this read touches more tables than before, so it can meet a writer in the other order) is simply run again, up to three times.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await ReadSummariesOnceAsync(connection, extraWhere, cancellationToken, parameters).ConfigureAwait(false);
            }
            catch (SqlException ex) when (attempt < 3 && ex.Number == 1205)
            {
                continue;
            }
        }
    }

    /// <summary>Runs the summaries statement once (see <see cref="ReadSummariesAsync"/>).</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="extraWhere">A constant SQL fragment starting with AND.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="parameters">The parameters of the statement.</param>
    /// <returns>The summaries ordered by name.</returns>
    private static async Task<IReadOnlyList<ConnectionSummary>> ReadSummariesOnceAsync(
        SqlConnection connection, string extraWhere, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT c.ConnectionId, c.DefinitionId, d.[Key], c.Name, c.Description, c.ActiveRevisionId, c.CreatedAt, c.ArchivedAt, c.[RowVersion],
                     CASE WHEN d.OwnerConnectionId = c.ConnectionId THEN 1 ELSE 0 END,
                     d.EngineType, d.Provider, rv.BaseUrl, rd.ServerName, rd.Port, rd.DatabaseName,
                     (SELECT COUNT(DISTINCT t.ToolId) FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
                      WHERE tv.ConnectionId = c.ConnectionId AND t.TenantId = c.TenantId AND t.ArchivedAt IS NULL),
                     rv.CredentialTargetType, rv.CredentialScopeName
              FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              OUTER APPLY (SELECT TOP 1 r.RevisionId, r.BaseUrl, r.CredentialTargetType, r.CredentialScopeName FROM connectors.ConnectionRevisions r
                           WHERE r.ConnectionId = c.ConnectionId AND r.TenantId = c.TenantId AND r.Status IN (N'Active', N'Draft')
                           ORDER BY CASE r.Status WHEN N'Active' THEN 0 ELSE 1 END, r.RevisionNumber DESC) rv
              LEFT JOIN connectors.RelationalConnectionDetails rd ON rd.RevisionId = rv.RevisionId AND rd.ConnectionId = c.ConnectionId AND rd.TenantId = c.TenantId
              WHERE c.TenantId = @T" + extraWhere + " ORDER BY c.Name;",
            parameters);
        var list = new List<ConnectionSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var engine = reader.GetString(10);
            var target = reader.IsDBNull(13)
                ? ConnectionTypeKeys.HostTarget(reader.IsDBNull(12) ? null : reader.GetString(12))
                : ConnectionTypeKeys.DatabaseTarget(reader.GetString(13), reader.GetInt32(14), reader.GetString(15));
            list.Add(new ConnectionSummary(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.GetDateTime(6), !reader.IsDBNull(7), SqlConnectorSupport.Token(reader, 8), reader.GetInt32(9) == 1,
                ConnectionTypeKeys.For(engine, reader.GetString(11)), target, reader.GetInt32(16),
                reader.IsDBNull(17) ? null : reader.GetString(17), reader.IsDBNull(18) ? null : reader.GetString(18)));
        }

        return list;
    }
}

