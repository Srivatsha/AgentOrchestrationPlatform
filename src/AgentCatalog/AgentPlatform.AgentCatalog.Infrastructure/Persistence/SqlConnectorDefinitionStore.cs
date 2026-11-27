// File: SqlConnectorDefinitionStore.cs
// SQL Server persistence for connector definitions and versions (connectors.ConnectorDefinitions, ConnectorDefinitionVersions;
// build-connector-framework, D1, D2). Every statement filters by the caller's tenant, so a foreign row is absent exactly like a missing
// one (C2). Writes run in one short transaction that locks parent before child (definition, then version), repeating the order the
// migration documents. Publish locks the version row (UPDLOCK, HOLDLOCK), compares the row version under the lock, runs the caller's
// validation over the locked content, then sets Published; the SQL triggers repeat immutability, forward-only status and maker-checker.
// No external call is made while a lock is held. Parameterized SQL only.
// build-project-connections-b (SE-B10, D5): the draft save (which the file import and import-by-URL accept also use) and the publish apply the "a key keeps its meaning" rule to a Relational
// manifest over every ever-published version of the definition, under the definition row lock (publish takes it BEFORE the version row, so the lock order is the same as the draft save's).

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Connector definition persistence over SQL Server.</summary>
public sealed class SqlConnectorDefinitionStore : IConnectorDefinitionStore
{
    private const string VersionSelect = @"
        SELECT v.DefinitionVersionId, v.DefinitionId, d.[Key], d.EngineType, d.Provider, v.VersionNumber, v.Status, v.ManifestJson, v.ManifestSha256,
               v.AuthoredBy, v.AuthoredAt, v.PublishedBy, v.PublishedAt, v.StatusChangedBy, v.StatusChangedAt, v.[RowVersion],
               CASE WHEN d.ArchivedAt IS NULL THEN 0 ELSE 1 END, d.OwnerConnectionId
        FROM connectors.ConnectorDefinitionVersions v
        INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = v.DefinitionId AND d.TenantId = v.TenantId ";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlConnectorDefinitionStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Insert the definition row (tenant and creator from the caller); a taken (tenant, key) is a conflict (2627).
    /// 2. Insert version 1 as a Draft with the caller as author, in the same transaction.
    /// </remarks>
    public Task<DefinitionCreated> InsertAsync(Guid tenantId, Guid userId, NewDefinition definition, string manifestJson, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var definitionId = Guid.NewGuid();
            var versionId = Guid.NewGuid();
            await using (var insert = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, Description, IconKey, CreatedBy)
                  VALUES (@D, @T, @K, @E, @P, @N, @Ds, @I, @U);",
                ("@D", definitionId), ("@T", tenantId), ("@K", definition.Key), ("@E", definition.Engine), ("@P", definition.Provider),
                ("@N", definition.DisplayName), ("@Ds", definition.Description ?? string.Empty), ("@I", definition.IconKey), ("@U", userId)))
            {
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var version = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy)
                  VALUES (@V, @D, @T, 1, N'Draft', @M, @U);",
                ("@V", versionId), ("@D", definitionId), ("@T", tenantId), ("@M", manifestJson), ("@U", userId)))
            {
                await version.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return new DefinitionCreated(definitionId, versionId);
        }, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<DefinitionSummary>> ListAsync(Guid tenantId, bool includeArchived, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadSummariesAsync(connection, includeArchived ? string.Empty : " AND d.ArchivedAt IS NULL", cancellationToken, ("@T", tenantId)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DefinitionDetail?> FindAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var summary = (await ReadSummariesAsync(connection, " AND d.DefinitionId = @D", cancellationToken, ("@T", tenantId), ("@D", definitionId)).ConfigureAwait(false)).FirstOrDefault();
        if (summary is null)
        {
            return null;
        }

        var versions = new List<DefinitionVersionSummary>();
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DefinitionVersionId, VersionNumber, Status, AuthoredBy, AuthoredAt, PublishedBy, PublishedAt, [RowVersion]
              FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND TenantId = @T ORDER BY VersionNumber DESC;",
            ("@D", definitionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            versions.Add(new DefinitionVersionSummary(
                reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2), reader.GetGuid(3), reader.GetDateTime(4),
                reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetDateTime(6), SqlConnectorSupport.Token(reader, 7)));
        }

        return new DefinitionDetail(summary, versions);
    }

    /// <inheritdoc />
    public async Task<DefinitionVersionRecord?> FindVersionAsync(Guid tenantId, Guid definitionVersionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadVersionAsync(connection, null, tenantId, definitionVersionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the definition row (UPDLOCK, HOLDLOCK) in the caller's tenant; missing is not-found, archived is a conflict.
    /// 2. When a Draft exists, replace its manifest and make the caller its author; otherwise insert the next version number as a Draft.
    /// </remarks>
    public Task<Guid> SaveDraftAsync(Guid tenantId, Guid definitionId, Guid userId, string manifestJson, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockDefinitionAsync(connection, transaction, tenantId, definitionId, requireActive: true, cancellationToken).ConfigureAwait(false);

            // SE-B10 (D5): under the definition lock, a Relational draft may not reuse a published key with other content (legacy draft save and file import both land here).
            await SqlConnectorSupport.EnforceOperationKeyRuleAsync(connection, transaction, tenantId, definitionId, manifestJson, cancellationToken).ConfigureAwait(false);
            Guid? draftId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT DefinitionVersionId FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND Status = N'Draft';", ("@D", definitionId)))
            {
                draftId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
            }

            if (draftId is { } existing)
            {
                await using var update = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = @M, AuthoredBy = @U, AuthoredAt = SYSUTCDATETIME()
                      WHERE DefinitionVersionId = @V AND Status = N'Draft';",
                    ("@M", manifestJson), ("@U", userId), ("@V", existing));
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return existing;
            }

            var newId = Guid.NewGuid();
            await using var insert = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy)
                  SELECT @V, @D, @T, ISNULL(MAX(VersionNumber), 0) + 1, N'Draft', @M, @U FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;",
                ("@V", newId), ("@D", definitionId), ("@T", tenantId), ("@M", manifestJson), ("@U", userId));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return newId;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the version row (UPDLOCK, HOLDLOCK) in the caller's tenant; missing or foreign is not-found.
    /// 2. A version that is not a Draft is a conflict. A stale row version is a conflict and nothing changes (C5).
    /// 3. Run the caller's validation over the locked content (full validator, author check).
    /// 4. UPDATE to Published with the publisher, time and the SHA-256 of the manifest; the trigger repeats author != publisher.
    /// </remarks>
    public Task PublishAsync(Guid tenantId, Guid definitionVersionId, Guid userId, byte[] expectedRowVersion, Action<DefinitionVersionRecord> validate, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            // SE-B10 (D5): lock order definition, then version (as the draft save does). Find the definition without a lock, lock it, then lock and read the version.
            Guid definitionId;
            await using (var owner = SqlCatalogSupport.Command(
                connection, transaction, "SELECT DefinitionId FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @V AND TenantId = @T;", ("@V", definitionVersionId), ("@T", tenantId)))
            {
                definitionId = await owner.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid? ?? throw new AgentCatalogNotFoundException();
            }

            await LockDefinitionAsync(connection, transaction, tenantId, definitionId, requireActive: false, cancellationToken).ConfigureAwait(false);
            var version = await ReadVersionAsync(connection, transaction, tenantId, definitionVersionId, cancellationToken, lockRow: true).ConfigureAwait(false)
                ?? throw new AgentCatalogNotFoundException();
            if (!string.Equals(version.Status, "Draft", StringComparison.Ordinal))
            {
                throw new AgentCatalogConflictException("This version is not a draft.");
            }

            if (!SqlCatalogSupport.RowVersionMatches(version.RowVersion, expectedRowVersion))
            {
                throw new AgentCatalogConflictException(SqlCatalogSupport.StaleVersionMessage);
            }

            validate(version);

            // SE-B10 (D5): re-check over every ever-published version inside the publish transaction, under the definition row lock taken above.
            await SqlConnectorSupport.EnforceOperationKeyRuleAsync(connection, transaction, tenantId, definitionId, version.ManifestJson, cancellationToken).ConfigureAwait(false);

            var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version.ManifestJson))).ToLowerInvariant();
            await using var publish = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE connectors.ConnectorDefinitionVersions
                  SET Status = N'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME()
                  WHERE DefinitionVersionId = @V AND Status = N'Draft';",
                ("@U", userId), ("@H", sha), ("@V", definitionVersionId));
            if (await publish.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new AgentCatalogConflictException("This version is not a draft.");
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task DeprecateAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var version = await ReadVersionAsync(connection, transaction, tenantId, definitionVersionId, cancellationToken, lockRow: true).ConfigureAwait(false)
                ?? throw new AgentCatalogNotFoundException();
            if (version.Status == "Deprecated")
            {
                return true;
            }

            if (version.Status != "Published")
            {
                throw new AgentCatalogConflictException("Only a Published version can be deprecated.");
            }

            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V AND Status = N'Published';",
                ("@U", userId), ("@V", definitionVersionId));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task ArchiveDefinitionAsync(Guid tenantId, Guid definitionId, Guid userId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockDefinitionAsync(connection, transaction, tenantId, definitionId, requireActive: false, cancellationToken).ConfigureAwait(false);
            await using (var archive = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectorDefinitions SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE DefinitionId = @D AND ArchivedAt IS NULL;",
                ("@U", userId), ("@D", definitionId)))
            {
                await archive.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var versions = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME()
                  WHERE DefinitionId = @D AND TenantId = @T AND Status <> N'Archived';",
                ("@U", userId), ("@D", definitionId), ("@T", tenantId));
            await versions.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public Task ArchiveVersionAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var version = await ReadVersionAsync(connection, transaction, tenantId, definitionVersionId, cancellationToken, lockRow: true).ConfigureAwait(false)
                ?? throw new AgentCatalogNotFoundException();
            if (version.Status == "Archived")
            {
                return true;
            }

            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V AND Status <> N'Archived';",
                ("@U", userId), ("@V", definitionVersionId));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Locks the definition row in the tenant; not-found when absent, conflict when archived and an active one is required.</summary>
    private static async Task LockDefinitionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid definitionId, bool requireActive, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END FROM connectors.ConnectorDefinitions WITH (UPDLOCK, HOLDLOCK) WHERE DefinitionId = @D AND TenantId = @T;",
            ("@D", definitionId), ("@T", tenantId));
        var archived = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as int? ?? throw new AgentCatalogNotFoundException();
        if (requireActive && archived == 1)
        {
            throw new AgentCatalogConflictException("The definition is archived.");
        }
    }

    /// <summary>Reads one version in the tenant, optionally taking UPDLOCK and HOLDLOCK on the version row.</summary>
    internal static async Task<DefinitionVersionRecord?> ReadVersionAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid definitionVersionId, CancellationToken cancellationToken, bool lockRow = false)
    {
        var sql = lockRow
            ? VersionSelect.Replace("connectors.ConnectorDefinitionVersions v", "connectors.ConnectorDefinitionVersions v WITH (UPDLOCK, HOLDLOCK)", StringComparison.Ordinal)
            : VersionSelect;
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, sql + "WHERE v.DefinitionVersionId = @V AND v.TenantId = @T;", ("@V", definitionVersionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? MapVersion(reader) : null;
    }

    /// <summary>Maps one row of <see cref="VersionSelect"/>.</summary>
    internal static DefinitionVersionRecord MapVersion(SqlDataReader reader) => new(
        reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.GetString(6),
        reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8).Trim(), reader.GetGuid(9), reader.GetDateTime(10),
        reader.IsDBNull(11) ? null : reader.GetGuid(11), reader.IsDBNull(12) ? null : reader.GetDateTime(12),
        reader.IsDBNull(13) ? null : reader.GetGuid(13), reader.IsDBNull(14) ? null : reader.GetDateTime(14),
        SqlConnectorSupport.Token(reader, 15), reader.GetInt32(16) == 1, reader.IsDBNull(17) ? null : reader.GetGuid(17));

    /// <summary>The select used by <see cref="ConnectorVersionSelect"/> consumers (the connection store reads the newest version's schema).</summary>
    internal static string ConnectorVersionSelect => VersionSelect;

    /// <summary>Reads definition summaries matching a constant WHERE fragment (the tenant filter is always applied).</summary>
    private static async Task<IReadOnlyList<DefinitionSummary>> ReadSummariesAsync(
        SqlConnection connection, string extraWhere, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT d.DefinitionId, d.[Key], d.EngineType, d.Provider, d.DisplayName, d.Description, d.IconKey, d.CreatedAt, d.ArchivedAt,
                     (SELECT MAX(v.VersionNumber) FROM connectors.ConnectorDefinitionVersions v WHERE v.DefinitionId = d.DefinitionId),
                     (SELECT TOP 1 v.DefinitionVersionId FROM connectors.ConnectorDefinitionVersions v WHERE v.DefinitionId = d.DefinitionId AND v.Status = N'Draft'),
                     (SELECT TOP 1 v.DefinitionVersionId FROM connectors.ConnectorDefinitionVersions v WHERE v.DefinitionId = d.DefinitionId AND v.Status = N'Published' ORDER BY v.VersionNumber DESC),
                     (SELECT MAX(v.VersionNumber) FROM connectors.ConnectorDefinitionVersions v WHERE v.DefinitionId = d.DefinitionId AND v.Status = N'Published'),
                     d.OwnerConnectionId
              FROM connectors.ConnectorDefinitions d WHERE d.TenantId = @T" + extraWhere + " ORDER BY d.DisplayName, d.[Key];",
            parameters);
        var list = new List<DefinitionSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new DefinitionSummary(
                reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetDateTime(7), !reader.IsDBNull(8), reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.IsDBNull(10) ? null : reader.GetGuid(10),
                reader.IsDBNull(11) ? null : reader.GetGuid(11), reader.IsDBNull(12) ? null : reader.GetInt32(12), reader.IsDBNull(13) ? null : reader.GetGuid(13)));
        }

        return list;
    }
}
