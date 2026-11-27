// File: SqlConnectionDataStore.cs
// SQL Server read of the state the data routes work from (build-project-connections-b D3, slice B3a): one connection of the caller's tenant with its definition (engine, provider, owner), every
// version of the definition (status, ever-published flag, manifest), the connection's Active and Draft revision pointers, the content of the revision a save copies (Draft, else Active) and the
// newest submission. Every statement filters by the caller's tenant, so a foreign connection is absent exactly like a missing one. Read only; parameterized SQL only; never writes.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Data;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads the data state of a connection over SQL Server.</summary>
public sealed class SqlConnectionDataStore : IConnectionDataStore
{
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlConnectionDataStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the connection with its definition and Active pointer by tenant and connection id (none is null).
    /// 2. Read every version of the definition, oldest first.
    /// 3. Read the Draft revision pointer and the content of the Draft revision, else the Active one.
    /// 4. Read the newest submission.
    /// </remarks>
    public async Task<ConnectionDataState?> ReadAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        Guid definitionId;
        string name;
        string description;
        bool archived;
        string engine;
        string provider;
        Guid? owner;
        Guid? active;
        await using (var head = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT c.DefinitionId, c.Name, c.Description, CASE WHEN c.ArchivedAt IS NULL THEN 0 ELSE 1 END, d.EngineType, d.Provider, d.OwnerConnectionId, c.ActiveRevisionId
              FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              WHERE c.ConnectionId = @C AND c.TenantId = @T;",
            ("@C", connectionId), ("@T", tenantId)))
        await using (var reader = await head.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            definitionId = reader.GetGuid(0);
            name = reader.GetString(1);
            description = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
            archived = reader.GetInt32(3) == 1;
            engine = reader.GetString(4);
            provider = reader.GetString(5);
            owner = reader.IsDBNull(6) ? null : reader.GetGuid(6);
            active = reader.IsDBNull(7) ? null : reader.GetGuid(7);
        }

        var versions = new List<DataVersionState>();
        await using (var list = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DefinitionVersionId, VersionNumber, Status, CASE WHEN PublishedAt IS NULL THEN 0 ELSE 1 END, ManifestJson
              FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND TenantId = @T ORDER BY VersionNumber;",
            ("@D", definitionId), ("@T", tenantId)))
        await using (var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                versions.Add(new DataVersionState(reader.GetGuid(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt32(3) == 1, reader.GetString(4)));
            }
        }

        Guid? draft = null;
        Guid? contentRevision = null;
        ConnectionRevisionContent? content = null;
        await using (var revisions = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT TOP (1) RevisionId, Status, BaseUrl, ParametersJson, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall
              FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND TenantId = @T AND (Status = N'Draft' OR RevisionId = @A)
              ORDER BY CASE Status WHEN N'Draft' THEN 0 ELSE 1 END;",
            ("@C", connectionId), ("@T", tenantId), ("@A", active)))
        await using (var reader = await revisions.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                contentRevision = reader.GetGuid(0);
                draft = reader.GetString(1) == "Draft" ? contentRevision : null;
                content = new ConnectionRevisionContent(
                    reader.GetString(2), reader.IsDBNull(3) ? "{}" : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6));
            }
        }

        DataSubmissionState? submission = null;
        await using (var latest = SqlCatalogSupport.Command(
            connection, null,
            "SELECT TOP (1) SubmissionId, Status, DefinitionVersionId FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND TenantId = @T ORDER BY SubmittedAt DESC;",
            ("@C", connectionId), ("@T", tenantId)))
        await using (var reader = await latest.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                submission = new DataSubmissionState(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
            }
        }

        return new ConnectionDataState(connectionId, name, description, archived, definitionId, engine, provider, owner, active, draft, contentRevision, content, versions, submission);
    }
}
