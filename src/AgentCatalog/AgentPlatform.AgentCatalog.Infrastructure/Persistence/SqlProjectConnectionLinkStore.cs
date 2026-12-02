// File: SqlProjectConnectionLinkStore.cs
// The SQL implementation of IProjectConnectionLinkStore over the tables of migration 0069 (connectors.ProjectConnectionLinks, ProjectConnectionLinkRevisions,
// ProjectConnectionLinkOperations; build-project-connections A3). Every statement is parameterised and filtered by the tenant the caller passes (from the validated principal), so a foreign
// row is a missing row. Nothing here reads, writes or returns a username, password, vault path or secret name: the asset's pair is a pointer.
//
// WRITES follow the order the triggers need:
//   * create        link row, then its first Pending revision (number 1) with its operation rows (a Selected revision needs them while still Pending);
//   * change        the link row is locked (UPDLOCK, HOLDLOCK), the approved pointer compared, the next number taken, the revision and operations inserted;
//   * approve       ONE transaction: lock the link and the revision, read the SE-P10 snapshot, run the service's re-check, then mark the old Approved revision Superseded, mark this one
//                   Approved, then move ApprovedRevisionId (the unique Approved index and the pointer trigger require exactly that order);
//   * reject / withdraw / remove   a conditional update on Status = 'Pending'; the first revision of a link, once rejected or withdrawn, removes the link so a new request can be made;
//                   removing a link withdraws its Pending revision in the same transaction.
// SQL errors are translated to the brief's codes (never a 500): 2601/2627 on the live-link indexes LINK_EXISTS, on the one-Pending index CHANGE_PENDING; 547 on the decision CHECK
// MAKER_CHECKER; the trigger errors 50500 to 50531 LINK_CHANGED, ALREADY_DECIDED, LINK_TARGET_NOT_FOUND or DATA_SCOPE_INVALID. A deadlock victim is retried up to three times.
// Replay safety: this store is called only from Platform API request handling, never from orchestration code.
// Slice L3 (migration 0074): the store also holds the LINK LOGIN CHECK job rows and evidence. A LinkLoginCheck job is inserted on the connection's ACTIVE revision under the connection lock (limits
// counted from the job table: per minute and 20 per user / 100 per tenant per rolling hour); the Platform API never writes a result column (the Runner completes the job). Evidence is the newest
// Completed check of ANY revision of the link whose TestedTargetSha256 equals WriteRightsTarget.Hash(the revision's pair, the connection's ACTIVE server/port/database), judged by the shared
// LoginWriteRights.Judge; the approval transaction reads it again under its locks and refuses WRITABLE_LOGIN_NOT_ALLOWED through the service's re-check.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>SQL store of project connection links.</summary>
public sealed class SqlProjectConnectionLinkStore : IProjectConnectionLinkStore
{
    private const string ConnectionFactsSql = @"
SELECT c.ConnectionId, c.Name, d.EngineType, d.Provider, c.ArchivedAt, c.ActiveRevisionId, r.CredentialTargetType, r.CredentialScopeName, mb.Protocol,
       r.BaseUrl, rd.ServerName, rd.Port, rd.DatabaseName, mb.ServerName, mb.MailboxAddress, mb.SendEnabled
FROM connectors.Connections c
INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
LEFT JOIN connectors.ConnectionRevisions r ON r.RevisionId = c.ActiveRevisionId AND r.ConnectionId = c.ConnectionId AND r.TenantId = c.TenantId
LEFT JOIN connectors.RelationalConnectionDetails rd ON rd.RevisionId = r.RevisionId AND rd.ConnectionId = c.ConnectionId AND rd.TenantId = c.TenantId
LEFT JOIN connectors.MailboxConnectionDetails mb ON mb.RevisionId = r.RevisionId AND mb.ConnectionId = c.ConnectionId AND mb.TenantId = c.TenantId
WHERE c.TenantId = @T AND c.ConnectionId = @C;";

    private const string AssetSql = @"
SELECT AssetId, Name, ProjectId, CredentialTargetType, CredentialScopeName, CredentialKind
FROM assets.Assets
WHERE TenantId = @T AND AssetTypeId = 5 AND CredentialTargetType IS NOT NULL AND CredentialScopeName IS NOT NULL";

    private const string LinkSql = @"
SELECT l.LinkId, l.TenantId, l.ConnectionId, c.Name, d.EngineType, d.Provider, l.ProjectId, p.Name, l.Origin, l.ApprovedRevisionId, l.CreatedAt, l.RemovedAt
FROM connectors.ProjectConnectionLinks l
INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId AND c.TenantId = l.TenantId
INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId
WHERE l.TenantId = @T";

    private const string RevisionSql = @"
SELECT r.RevisionId, r.LinkId, r.RevisionNumber, r.ChangeKind, r.Status, r.CredentialAssetId, a.Name, a.ProjectId, a.CredentialKind, r.CredentialTargetType, r.CredentialScopeName, r.DataScope,
       (SELECT COUNT(*) FROM connectors.ProjectConnectionLinkOperations o WHERE o.RevisionId = r.RevisionId), r.RequestedBy, r.RequestedAt, r.DecidedBy, r.DecidedAt, r.AllowSend
FROM connectors.ProjectConnectionLinkRevisions r
LEFT JOIN assets.Assets a ON a.AssetId = r.CredentialAssetId
WHERE r.TenantId = @T";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlProjectConnectionLinkStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task<LinkConnectionFacts?> FindConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadConnectionAsync(connection, null, tenantId, connectionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<LinkAssetFacts?> FindAssetAsync(Guid tenantId, Guid assetId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadAssetAsync(connection, null, tenantId, assetId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<ScopeRegistrationFacts> FindScopeRegistrationAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadScopeAsync(connection, null, tenantId, targetType, scopeName, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the tenant's Credential assets that are shared (ProjectId NULL) or of the named project (all shared ones when no project is named), by name.</remarks>
    public async Task<IReadOnlyList<LinkAssetFacts>> ListCredentialAssetsAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(connection, null, AssetSql + " AND (ProjectId IS NULL OR ProjectId = @P) ORDER BY Name;", ("@T", tenantId), ("@P", projectId));
        var list = new List<LinkAssetFacts>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(AssetOf(reader));
        }

        return list;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ConnectionOperation>> ListOperationsAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadOperationsAsync(connection, null, tenantId, connectionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: read the Draft version's manifest and the latest Published one of the connection's definition in the tenant; the waiting operations are the Draft's keys the Published one lacks (no Draft: none).</remarks>
    public async Task<IReadOnlyList<ConnectionOperation>> ListWaitingOperationsAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        string? draft = null;
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT TOP (1) v.ManifestJson FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitionVersions v ON v.DefinitionId = c.DefinitionId AND v.TenantId = c.TenantId
              WHERE c.TenantId = @T AND c.ConnectionId = @C AND v.Status = N'Draft';",
            ("@T", tenantId), ("@C", connectionId)))
        {
            draft = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        }

        if (draft is null)
        {
            return new List<ConnectionOperation>();
        }

        var published = (await ReadOperationsAsync(connection, null, tenantId, connectionId, cancellationToken).ConfigureAwait(false)).Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        return LinkOperationReader.Read(draft).Where(o => !published.Contains(o.Key)).ToList();
    }

    /// <inheritdoc/>
    public async Task<string?> FindProjectNameAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(connection, null, "SELECT Name FROM projects.Projects WHERE TenantId = @T AND ProjectId = @P;", ("@T", tenantId), ("@P", projectId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LinkRecord>> ListByConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadLinksAsync(connection, null, " AND l.ConnectionId = @C AND l.RemovedAt IS NULL", new[] { ("@T", (object?)tenantId), ("@C", connectionId) }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LinkRecord>> ListByProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadLinksAsync(connection, null, " AND l.ProjectId = @P AND l.RemovedAt IS NULL", new[] { ("@T", (object?)tenantId), ("@P", projectId) }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<LinkRecord?> FindLinkAsync(Guid tenantId, Guid linkId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return (await ReadLinksAsync(connection, null, " AND l.LinkId = @L", new[] { ("@T", (object?)tenantId), ("@L", linkId) }, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the live link of the tenant for the connection with ProjectId equal to the project, or ProjectId IS NULL for no project (never "any link", SE-P13).</remarks>
    public async Task<LinkRecord?> FindLiveLinkAsync(Guid tenantId, Guid connectionId, Guid? projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var where = projectId is null ? " AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND l.ProjectId IS NULL" : " AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND l.ProjectId = @P";
        var parameters = projectId is null ? new[] { ("@T", (object?)tenantId), ("@C", connectionId) } : new[] { ("@T", (object?)tenantId), ("@C", connectionId), ("@P", projectId) };
        return (await ReadLinksAsync(connection, null, where, parameters, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <inheritdoc/>
    public async Task<LinkRevisionDetail?> FindRevisionAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadDetailAsync(connection, null, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LinkRevisionDetail>> ListPendingAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var ids = new List<Guid>();
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT r.RevisionId FROM connectors.ProjectConnectionLinkRevisions r INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId
              WHERE r.TenantId = @T AND r.Status = N'Pending' AND l.RemovedAt IS NULL ORDER BY r.RequestedAt DESC;", ("@T", tenantId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        var list = new List<LinkRevisionDetail>();
        foreach (var id in ids)
        {
            if (await ReadDetailAsync(connection, null, tenantId, id, cancellationToken).ConfigureAwait(false) is { } detail)
            {
                list.Add(detail);
            }
        }

        return list;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered COUNT over the same rows the pending list reads (Pending revision of a live link), leaving out the requester's own.</remarks>
    public async Task<int> CountPendingExcludingRequesterAsync(Guid tenantId, Guid excludeRequester, CancellationToken cancellationToken, Guid? projectId = null)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions r INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId
              WHERE r.TenantId = @T AND r.Status = N'Pending' AND l.RemovedAt IS NULL AND (r.RequestedBy IS NULL OR r.RequestedBy <> @U) AND (@P IS NULL OR l.ProjectId = @P);",
            ("@T", tenantId), ("@U", excludeRequester), ("@P", (object?)projectId ?? DBNull.Value));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LinkableConnectionRecord>> ListLinkableConnectionsAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT c.ConnectionId, c.Name, d.EngineType, d.Provider, r.BaseUrl, rd.ServerName, rd.Port, rd.DatabaseName, mb.ServerName, mb.MailboxAddress, mb.Protocol
              FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              INNER JOIN connectors.ConnectionRevisions r ON r.RevisionId = c.ActiveRevisionId AND r.ConnectionId = c.ConnectionId AND r.TenantId = c.TenantId
              LEFT JOIN connectors.RelationalConnectionDetails rd ON rd.RevisionId = r.RevisionId AND rd.ConnectionId = c.ConnectionId AND rd.TenantId = c.TenantId
              LEFT JOIN connectors.MailboxConnectionDetails mb ON mb.RevisionId = r.RevisionId AND mb.ConnectionId = c.ConnectionId AND mb.TenantId = c.TenantId
              WHERE c.TenantId = @T AND c.ArchivedAt IS NULL AND c.ActiveRevisionId IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM connectors.ProjectConnectionLinks l WHERE l.TenantId = c.TenantId AND l.ConnectionId = c.ConnectionId AND l.ProjectId = @P AND l.RemovedAt IS NULL)
              ORDER BY c.Name;", ("@T", tenantId), ("@P", projectId));
        var list = new List<LinkableConnectionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var destination = Destination(Text(reader, 4), Text(reader, 5), reader.IsDBNull(6) ? null : reader.GetInt32(6), Text(reader, 7), Text(reader, 8), Text(reader, 9));
            list.Add(new LinkableConnectionRecord(reader.GetGuid(0), reader.GetString(1), ConnectionTypeKeys.For(reader.GetString(2), reader.GetString(3)), destination));
        }

        return list;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: connections of the tenant whose Active or Draft revision names the pair (via connection), plus live links whose Pending or Approved revision froze it (via link); never by asset id.</remarks>
    public async Task<IReadOnlyList<AlsoReachesRow>> ListAlsoReachesAsync(Guid tenantId, string targetType, string scopeName, Guid? excludeLinkId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var list = new List<AlsoReachesRow>();
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DISTINCT c.Name FROM connectors.ConnectionRevisions r INNER JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
              WHERE r.TenantId = @T AND r.Status IN (N'Active', N'Draft') AND r.CredentialTargetType = @Ty AND r.CredentialScopeName = @S ORDER BY c.Name;",
            ("@T", tenantId), ("@Ty", targetType), ("@S", scopeName)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                list.Add(new AlsoReachesRow(reader.GetString(0), null, "connection"));
            }
        }

        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DISTINCT c.Name, p.Name
              FROM connectors.ProjectConnectionLinkRevisions r
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId AND l.RemovedAt IS NULL
              INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId AND c.TenantId = l.TenantId
              LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId
              WHERE r.TenantId = @T AND r.Status IN (N'Pending', N'Approved') AND r.CredentialTargetType = @Ty AND r.CredentialScopeName = @S AND (@X IS NULL OR l.LinkId <> @X)
              ORDER BY c.Name, p.Name;",
            ("@T", tenantId), ("@Ty", targetType), ("@S", scopeName), ("@X", excludeLinkId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                list.Add(new AlsoReachesRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), "link"));
            }
        }

        return list;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered count of the connection's live links whose ApprovedRevisionId names an Approved revision with exactly this frozen pair.</remarks>
    public async Task<int> CountLinksUsingPairAsync(Guid tenantId, Guid connectionId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT COUNT(*) FROM connectors.ProjectConnectionLinks l
              INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = l.ApprovedRevisionId AND r.LinkId = l.LinkId AND r.Status = N'Approved'
              WHERE l.TenantId = @T AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND r.CredentialTargetType = @Ty AND r.CredentialScopeName = @S;",
            ("@T", tenantId), ("@C", connectionId), ("@Ty", targetType), ("@S", scopeName));
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: intake counts per connection for the project; then workflow counts per connection: every version (drafts and promoted) of the project's non-deleted workflows is read with OPENJSON
    /// (the stored graph is the registry's canonical JSON: Nodes[].NodeType and Properties.AgentVersionId / ToolVersionId); an agent.invoke node's pinned agent version leads to its pinned tool
    /// versions' connections, a tool.run node's tool version to its own. The read is an estimate for display ("Used by"), never an access decision.
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, LinkUsage>> ReadUsageAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var workflows = new Dictionary<Guid, int>();
        var intakes = new Dictionary<Guid, int>();
        await using (var command = SqlCatalogSupport.Command(
            connection, null, "SELECT ConnectionId, COUNT(*) FROM intake.Intakes WHERE TenantId = @T AND ProjectId = @P GROUP BY ConnectionId;", ("@T", tenantId), ("@P", projectId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                intakes[reader.GetGuid(0)] = reader.GetInt32(1);
            }
        }

        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"WITH Nodes AS (
                SELECT d.WorkflowId, n.NodeType,
                       TRY_CONVERT(UNIQUEIDENTIFIER, CASE WHEN n.NodeType = N'agent.invoke' THEN n.AgentVersionText ELSE n.ToolVersionText END) AS PinId
                FROM registry.WorkflowDefinitions d
                INNER JOIN registry.WorkflowVersions v ON v.WorkflowId = d.WorkflowId
                CROSS APPLY OPENJSON(CASE WHEN ISJSON(v.GraphDocument) = 1 THEN v.GraphDocument ELSE N'{}' END, N'$.Nodes')
                    WITH (NodeType NVARCHAR(100) N'$.NodeType', AgentVersionText NVARCHAR(100) N'$.Properties.AgentVersionId', ToolVersionText NVARCHAR(100) N'$.Properties.ToolVersionId') n
                WHERE d.TenantId = @T AND d.ProjectId = @P AND d.DeletedAt IS NULL AND n.NodeType IN (N'agent.invoke', N'tool.run')),
              Used AS (
                SELECT nd.WorkflowId, tv.ConnectionId FROM Nodes nd
                INNER JOIN agents.AgentVersionTools avt ON avt.AgentVersionId = nd.PinId
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = avt.ToolVersionId AND tv.ConnectionId IS NOT NULL
                WHERE nd.NodeType = N'agent.invoke'
                UNION
                SELECT nd.WorkflowId, tv.ConnectionId FROM Nodes nd
                INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = nd.PinId AND tv.ConnectionId IS NOT NULL
                WHERE nd.NodeType = N'tool.run')
              SELECT ConnectionId, COUNT(DISTINCT WorkflowId) FROM Used GROUP BY ConnectionId;",
            ("@T", tenantId), ("@P", projectId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                workflows[reader.GetGuid(0)] = reader.GetInt32(1);
            }
        }

        return workflows.Keys.Concat(intakes.Keys).Distinct().ToDictionary(
            id => id, id => new LinkUsage(workflows.GetValueOrDefault(id), intakes.GetValueOrDefault(id)));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<Guid, string>> ReadDisplayNamesAsync(Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        if (userIds.Count == 0)
        {
            return names;
        }

        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var list = ParameterList("u", userIds.Cast<object?>().ToList(), out var parameters);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "SELECT u.UserId, u.DisplayName FROM tenancy.Users u INNER JOIN tenancy.TenantUsers tu ON tu.UserId = u.UserId WHERE tu.TenantId = @T AND u.UserId IN (" + list + ");",
            parameters.Append(("@T", (object?)tenantId)).ToArray());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            names[reader.GetGuid(0)] = reader.GetString(1);
        }

        return names;
    }

    /// <inheritdoc/>
    public Task CreateLinkAsync(NewLinkRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync<int>(
            async (connection, transaction) =>
            {
                await InsertLinkWithFirstRevisionAsync(connection, transaction, request, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);

    /// <summary>Inserts a link row and its first Pending revision inside the caller's transaction (shared by the link request and by the connection submission that carries a first link).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The caller's transaction.</param>
    /// <param name="request">The new link.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>Steps: insert the link (origin Requested, created by the requester); insert revision 1 as a Pending Create request with its operation rows.</remarks>
    internal static async Task InsertLinkWithFirstRevisionAsync(SqlConnection connection, SqlTransaction transaction, NewLinkRequest request, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection, transaction,
            "INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            cancellationToken, ("@L", request.LinkId), ("@T", request.TenantId), ("@C", request.ConnectionId), ("@P", request.ProjectId), ("@U", request.UserId)).ConfigureAwait(false);
        await InsertRevisionAsync(
            connection, transaction, request.TenantId, request.LinkId, request.RevisionId, 1, ProjectLinkRules.ChangeCreate, request.UserId, request.Asset, request.DataScope, request.OperationKeys, request.AllowSend, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task AddRevisionAsync(NewRevisionRequest request, CancellationToken cancellationToken) =>
        InTransactionAsync<int>(
            async (connection, transaction) =>
            {
                var link = await ReadLockedLinkAsync(connection, transaction, request.TenantId, request.LinkId, cancellationToken).ConfigureAwait(false);
                if (link is null || link.Value.Removed || link.Value.Approved != request.ExpectedApprovedRevisionId)
                {
                    throw LinkChanged();
                }

                await using var number = SqlCatalogSupport.Command(
                    connection, transaction, "SELECT ISNULL(MAX(RevisionNumber), 0) + 1 FROM connectors.ProjectConnectionLinkRevisions WHERE LinkId = @L;", ("@L", request.LinkId));
                var next = Convert.ToInt32(await number.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                await InsertRevisionAsync(
                    connection, transaction, request.TenantId, request.LinkId, request.RevisionId, next, request.ChangeKind, request.UserId, request.Asset, request.DataScope, request.OperationKeys, request.AllowSend, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);

    /// <inheritdoc/>
    public Task ApproveAsync(Guid tenantId, Guid revisionId, Guid deciderId, string? comment, Guid? expectedApprovedRevisionId, Func<ApprovalSnapshot, string?> validate, CancellationToken cancellationToken) =>
        InTransactionAsync<int>(
            async (connection, transaction) =>
            {
                await ApproveCoreAsync(connection, transaction, tenantId, revisionId, deciderId, comment, expectedApprovedRevisionId, validate, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);

    /// <summary>The approval of one Pending link revision inside the caller's transaction: lock, re-check, supersede the previous approved revision, approve, move the pointer.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The caller's transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="revisionId">The revision to approve.</param>
    /// <param name="deciderId">The approver.</param>
    /// <param name="comment">The decision comment, or null.</param>
    /// <param name="expectedApprovedRevisionId">The approved revision the decision was computed against (null for a first revision).</param>
    /// <param name="validate">The SE-P10 re-check over the locked rows; null means "unchanged".</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. R2 lock order: the connection row, then the revision, then the link (re-locking the connection is a no-op for a transaction that already holds it, as the connection approval does).
    /// 2. The revision must be Pending (ALREADY_DECIDED) and the link's approved pointer must equal the expected one (LINK_CHANGED).
    /// 3. Read the connection, login, scope registration, operations and evidence under the locks and run the re-check; any difference is LINK_CHANGED (or the read-only rule's own code).
    /// 4. Supersede the previously approved revision, mark this one Approved by the decider, and point the link at it. The triggers repeat the maker rule against the tenant setting.
    /// Shared by the link approval route and by the connection approval, which approves the tied first link in its own transaction (build-simple-approvals).
    /// </remarks>
    internal static async Task ApproveCoreAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid revisionId, Guid deciderId, string? comment, Guid? expectedApprovedRevisionId,
        Func<ApprovalSnapshot, string?>? validate, CancellationToken cancellationToken)
    {
        await LockConnectionOfRevisionAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
        var linkId = await LockRevisionAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
        var link = await ReadLockedLinkAsync(connection, transaction, tenantId, linkId, cancellationToken).ConfigureAwait(false) ?? throw LinkChanged();
        var detail = await ReadDetailAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw ProjectConnectionLinkException.TargetNotFound();
        if (detail.Revision.Status != ProjectLinkRules.StatusPending)
        {
            throw AlreadyDecided();
        }

        if (link.Approved != expectedApprovedRevisionId)
        {
            throw LinkChanged();
        }

        var facts = await ReadConnectionAsync(connection, transaction, tenantId, detail.Link.ConnectionId, cancellationToken).ConfigureAwait(false);
        var asset = detail.Revision.AssetId is { } assetId ? await ReadAssetAsync(connection, transaction, tenantId, assetId, cancellationToken).ConfigureAwait(false) : null;
        var scope = detail.Revision.TargetType is { } type && detail.Revision.ScopeName is { } name
            ? await ReadScopeAsync(connection, transaction, tenantId, type, name, cancellationToken).ConfigureAwait(false)
            : new ScopeRegistrationFacts(false, null);
        var operations = await ReadOperationsAsync(connection, transaction, tenantId, detail.Link.ConnectionId, cancellationToken).ConfigureAwait(false);
        var verdict = facts is not null && IsRelational(facts.TypeKey) && detail.Revision.ScopeName is not null
            ? (await ReadEvidenceAsync(connection, transaction, tenantId, detail.Link.LinkId, detail.Link.ConnectionId, detail.Revision.TargetType, detail.Revision.ScopeName, cancellationToken).ConfigureAwait(false)).Verdict
            : LoginRightsVerdict.NoEvidence;
        var reason = validate?.Invoke(new ApprovalSnapshot(detail, facts, asset, scope, operations.Select(o => o.Key).ToList(), operations, verdict));
        if (reason is not null)
        {
            throw reason == LinkLoginRule.RecheckReason
                ? new ProjectConnectionLinkException(LinkLoginRule.RefusalCode, 409, LinkLoginRule.RefusalMessage)
                : LinkChanged();
        }

        if (link.Approved is { } previous)
        {
            await ExecuteAsync(
                connection, transaction, "UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Superseded' WHERE RevisionId = @R AND Status = N'Approved';",
                cancellationToken, ("@R", previous)).ConfigureAwait(false);
        }

        var marked = await ExecuteAsync(
            connection, transaction,
            @"UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME(), DecisionComment = @K
               WHERE RevisionId = @R AND TenantId = @T AND Status = N'Pending';",
            cancellationToken, ("@U", deciderId), ("@K", string.IsNullOrEmpty(comment) ? null : comment), ("@R", revisionId), ("@T", tenantId)).ConfigureAwait(false);
        if (marked != 1)
        {
            throw AlreadyDecided();
        }

        await ExecuteAsync(
            connection, transaction, "UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L AND TenantId = @T;",
            cancellationToken, ("@R", revisionId), ("@L", linkId), ("@T", tenantId)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task RejectAsync(Guid tenantId, Guid revisionId, Guid deciderId, string? comment, CancellationToken cancellationToken) =>
        CloseAsync(tenantId, revisionId, deciderId, "Rejected", string.IsNullOrEmpty(comment) ? null : comment, cancellationToken);

    /// <inheritdoc/>
    public Task WithdrawAsync(Guid tenantId, Guid revisionId, Guid userId, CancellationToken cancellationToken) =>
        CloseAsync(tenantId, revisionId, userId, "Withdrawn", null, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> RemoveAsync(Guid tenantId, Guid linkId, Guid userId, CancellationToken cancellationToken) =>
        InTransactionAsync(
            async (connection, transaction) =>
            {
                var link = await ReadLockedLinkAsync(connection, transaction, tenantId, linkId, cancellationToken).ConfigureAwait(false);
                if (link is null || link.Value.Removed)
                {
                    return false;
                }

                await ExecuteAsync(
                    connection, transaction,
                    @"UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME()
                       WHERE LinkId = @L AND TenantId = @T AND Status = N'Pending';",
                    cancellationToken, ("@U", userId), ("@L", linkId), ("@T", tenantId)).ConfigureAwait(false);
                await ExecuteAsync(
                    connection, transaction,
                    "UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L AND TenantId = @T AND RemovedAt IS NULL;",
                    cancellationToken, ("@U", userId), ("@L", linkId), ("@T", tenantId)).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: one plain connection (no transaction): read the evidence the way the approval transaction does.</remarks>
    public async Task<LinkLoginEvidence> ReadLoginEvidenceAsync(Guid tenantId, Guid linkId, Guid connectionId, string? targetType, string? scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadEvidenceAsync(connection, null, tenantId, linkId, connectionId, targetType, scopeName, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: on one plain connection (no lock) the same counts the insert makes: per minute per user and per tenant (TEST_RATE_LIMITED, all job kinds), then LinkLoginCheck jobs per rolling hour per user and per tenant (LINK_LOGIN_CHECK_RATE_LIMITED). ADVISORY: the insert repeats them under the connection lock.</remarks>
    public async Task<string?> CheckLoginCheckLimitsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await LimitCodeAsync(connection, null, tenantId, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction, lock order connection, then the job row; the link tables are only read):
    /// 1. Find the link revision of the tenant and the connection of its link (none: the one 404).
    /// 2. Lock the connection row: archived, not Relational, no Active revision, no details row and a connection with no login of its own are 409 CONNECTION_ARCHIVED, NOT_RELATIONAL, CONNECTION_NOT_ACTIVE, NO_DETAILS, LINK_LOGIN_NOT_AVAILABLE.
    /// 3. Under the lock read the link revision again: a removed link, a revision that is not Pending or Approved or one with no pair is LINK_LOGIN_NOT_AVAILABLE.
    /// 4. The limits (TEST_RATE_LIMITED, LINK_LOGIN_CHECK_RATE_LIMITED, 429).
    /// 5. Insert the Pending job on the ACTIVE revision with the link revision id. The one-open-job index is JOB_OPEN; the trigger errors 50554 and 50555 are LINK_LOGIN_NOT_AVAILABLE.
    /// </remarks>
    public Task InsertLoginCheckAsync(Guid tenantId, Guid userId, Guid linkRevisionId, Guid jobId, CancellationToken cancellationToken) =>
        InTransactionAsync(
            async (connection, transaction) =>
            {
                Guid connectionId;
                await using (var find = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT l.ConnectionId FROM connectors.ProjectConnectionLinkRevisions r
                      INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId AND l.TenantId = r.TenantId
                      WHERE r.RevisionId = @R AND r.TenantId = @T;",
                    ("@R", linkRevisionId), ("@T", tenantId)))
                {
                    connectionId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid found ? found : throw ProjectConnectionLinkException.TargetNotFound();
                }

                Guid? active;
                bool hasOwnLogin;
                await using (var lockConnection = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT CASE WHEN c.ArchivedAt IS NULL THEN 0 ELSE 1 END, d.EngineType, c.ActiveRevisionId, a.CredentialScopeName
                      FROM connectors.Connections c WITH (UPDLOCK, HOLDLOCK)
                      INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
                      LEFT JOIN connectors.ConnectionRevisions a ON a.RevisionId = c.ActiveRevisionId AND a.ConnectionId = c.ConnectionId AND a.TenantId = c.TenantId
                      WHERE c.ConnectionId = @C AND c.TenantId = @T;",
                    ("@C", connectionId), ("@T", tenantId)))
                await using (var reader = await lockConnection.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        throw ProjectConnectionLinkException.TargetNotFound();
                    }

                    if (reader.GetInt32(0) == 1)
                    {
                        throw Coded("CONNECTION_ARCHIVED");
                    }

                    if (!string.Equals(reader.GetString(1), "Relational", StringComparison.Ordinal))
                    {
                        throw Coded("NOT_RELATIONAL");
                    }

                    active = reader.IsDBNull(2) ? null : reader.GetGuid(2);
                    hasOwnLogin = !reader.IsDBNull(3);
                }

                if (active is null)
                {
                    throw Coded("CONNECTION_NOT_ACTIVE");
                }

                await using (var details = SqlCatalogSupport.Command(
                    connection, transaction,
                    "SELECT COUNT(*) FROM connectors.RelationalConnectionDetails WHERE RevisionId = @A AND ConnectionId = @C AND TenantId = @T;",
                    ("@A", active.Value), ("@C", connectionId), ("@T", tenantId)))
                {
                    if ((int)(await details.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0) == 0)
                    {
                        throw Coded("NO_DETAILS");
                    }
                }

                if (!hasOwnLogin)
                {
                    throw Coded(LinkLoginRule.NotAvailableCode);
                }

                await using (var state = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"SELECT COUNT(*) FROM connectors.ProjectConnectionLinkRevisions r
                      INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId AND l.TenantId = r.TenantId
                      WHERE r.RevisionId = @R AND r.TenantId = @T AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND r.[Status] IN (N'Pending', N'Approved') AND r.CredentialScopeName IS NOT NULL;",
                    ("@R", linkRevisionId), ("@T", tenantId), ("@C", connectionId)))
                {
                    if ((int)(await state.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0) == 0)
                    {
                        throw Coded(LinkLoginRule.NotAvailableCode);
                    }
                }

                if (await LimitCodeAsync(connection, transaction, tenantId, userId, cancellationToken).ConfigureAwait(false) is { } limit)
                {
                    throw new ProjectConnectionLinkException(limit, 429, LinkLoginRule.MessageFor(limit));
                }

                await ExecuteAsync(
                    connection, transaction,
                    @"INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId)
                      VALUES (@J, @T, @C, @A, @U, N'LinkLoginCheck', @R);",
                    cancellationToken, ("@J", jobId), ("@T", tenantId), ("@C", connectionId), ("@A", active.Value), ("@U", userId), ("@R", linkRevisionId)).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered SELECT of the LinkLoginCheck job by id and link revision; its own verdict is judged against the hash the Runner stored (so only a job that completed OK for a target has one); nothing else is selected.</remarks>
    public async Task<LinkLoginCheckJobRead?> ReadLoginCheckJobAsync(Guid tenantId, Guid linkRevisionId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT Status, OutcomeCode, WarningCodes, TestedTargetSha256, CompletedAt FROM connectors.RelationalIntrospectionJobs
              WHERE JobId = @J AND TenantId = @T AND LinkRevisionId = @R AND JobKind = N'LinkLoginCheck';",
            ("@J", jobId), ("@T", tenantId), ("@R", linkRevisionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var status = reader.GetString(0);
        var outcome = Text(reader, 1);
        var tested = Text(reader, 3);
        var verdict = tested is null ? LoginRightsVerdict.NoEvidence : LoginWriteRights.Judge(status, outcome, Text(reader, 2), tested, tested);
        return new LinkLoginCheckJobRead(jobId, status, outcome, reader.IsDBNull(4) ? null : reader.GetDateTime(4), verdict);
    }

    /// <summary>The evidence lookup shared by the view and the approval transaction.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="linkId">The link.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="targetType">The revision's frozen target type, or null.</param>
    /// <param name="scopeName">The revision's frozen scope name, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The verdict, when it was checked and whether the connection has an open job.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Is a job open on the connection (Pending or Running)?
    /// 2. Read the connection's ACTIVE destination (server, port, database): none (not Relational, no Active revision) or no pair on the revision is NoEvidence.
    /// 3. Hash (pair + destination) with the one pure function; read the newest Completed LinkLoginCheck of any revision of this link with exactly that stored hash (a login swap or a destination change finds none).
    /// 4. Judge it with LoginWriteRights.Judge (not OK, no hash or another hash is NoEvidence).
    /// </remarks>
    private static async Task<LinkLoginEvidence> ReadEvidenceAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid linkId, Guid connectionId, string? targetType, string? scopeName, CancellationToken cancellationToken)
    {
        bool open;
        await using (var openCommand = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM connectors.RelationalIntrospectionJobs WHERE TenantId = @T AND ConnectionId = @C AND [Status] IN (N'Pending', N'Running')) THEN 1 ELSE 0 END;",
            ("@T", tenantId), ("@C", connectionId)))
        {
            open = Convert.ToInt32(await openCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
        }

        if (scopeName is null)
        {
            return new LinkLoginEvidence(LoginRightsVerdict.NoEvidence, null, open);
        }

        string? server = null;
        string? database = null;
        var port = 0;
        await using (var destination = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT rd.ServerName, rd.Port, rd.DatabaseName FROM connectors.Connections c
              INNER JOIN connectors.RelationalConnectionDetails rd ON rd.TenantId = c.TenantId AND rd.ConnectionId = c.ConnectionId AND rd.RevisionId = c.ActiveRevisionId
              WHERE c.TenantId = @T AND c.ConnectionId = @C;",
            ("@T", tenantId), ("@C", connectionId)))
        await using (var reader = await destination.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                server = reader.GetString(0);
                port = reader.GetInt32(1);
                database = reader.GetString(2);
            }
        }

        if (server is null || database is null)
        {
            return new LinkLoginEvidence(LoginRightsVerdict.NoEvidence, null, open);
        }

        var hash = WriteRightsTarget.Hash(targetType, scopeName, server, port, database);
        await using var evidence = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT TOP (1) j.Status, j.OutcomeCode, j.WarningCodes, j.TestedTargetSha256, j.CompletedAt
              FROM connectors.RelationalIntrospectionJobs j
              INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.TenantId = j.TenantId AND r.RevisionId = j.LinkRevisionId
              WHERE j.TenantId = @T AND j.JobKind = N'LinkLoginCheck' AND j.Status = N'Completed' AND j.TestedTargetSha256 = @H AND r.LinkId = @L
              ORDER BY j.CompletedAt DESC, j.RequestedAt DESC;",
            ("@T", tenantId), ("@H", hash), ("@L", linkId));
        await using var found = await evidence.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await found.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new LinkLoginEvidence(LoginRightsVerdict.NoEvidence, null, open);
        }

        var verdict = LoginWriteRights.Judge(found.GetString(0), Text(found, 1), Text(found, 2), Text(found, 3), hash);
        return new LinkLoginEvidence(verdict, found.IsDBNull(4) ? null : found.GetDateTime(4), open);
    }

    /// <summary>Counts the link login check limits (the same statements before and inside the insert transaction).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userId">The requester.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>TEST_RATE_LIMITED, LINK_LOGIN_CHECK_RATE_LIMITED or null.</returns>
    /// <remarks>Steps: jobs of any kind requested in the last minute per user (10) and per tenant (30), the limits every relational job request shares; then LinkLoginCheck jobs in the last hour per user (20) and per tenant (100).</remarks>
    private static async Task<string?> LimitCodeAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        async Task<int> Count(string window, bool onlyChecks, bool perUser)
        {
            await using var command = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE TenantId = @T" + (perUser ? " AND RequestedBy = @U" : string.Empty)
                + (onlyChecks ? " AND JobKind = N'LinkLoginCheck'" : string.Empty) + " AND RequestedAt > " + window + ";",
                ("@T", tenantId), ("@U", userId));
            return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
        }

        const string minute = "DATEADD(MINUTE, -1, SYSUTCDATETIME())";
        const string hour = "DATEADD(HOUR, -1, SYSUTCDATETIME())";
        if (await Count(minute, false, true).ConfigureAwait(false) >= SqlRelationalJobStore.PerUserPerMinute || await Count(minute, false, false).ConfigureAwait(false) >= SqlRelationalJobStore.PerTenantPerMinute)
        {
            return LinkLoginRule.MinuteLimitCode;
        }

        return await Count(hour, true, true).ConfigureAwait(false) >= LinkLoginRule.PerUserPerHour || await Count(hour, true, false).ConfigureAwait(false) >= LinkLoginRule.PerTenantPerHour
            ? LinkLoginRule.HourlyLimitCode
            : null;
    }

    /// <summary>The 409 refusal of a code of slice L3 with its fixed text.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException Coded(string code) => new(code, 409, LinkLoginRule.MessageFor(code));

    /// <summary>Tells whether a connection type key is a Relational connection.</summary>
    /// <param name="typeKey">The type key.</param>
    /// <returns>True for Relational.</returns>
    private static bool IsRelational(string typeKey) => LinkLoginRule.IsRelational(typeKey);

    /// <summary>Rejects or withdraws a Pending revision in one transaction and, when it was the link's first revision, removes the link.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="userId">The decider or withdrawer.</param>
    /// <param name="status">Rejected or Withdrawn.</param>
    /// <param name="comment">The decision comment, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>Steps: lock the revision and its link; the conditional update moves only a Pending revision (0 rows is ALREADY_DECIDED); a link with no approved revision is then removed so a new request can be made.</remarks>
    private Task CloseAsync(Guid tenantId, Guid revisionId, Guid userId, string status, string? comment, CancellationToken cancellationToken) =>
        InTransactionAsync<int>(
            async (connection, transaction) =>
            {
                var linkId = await LockRevisionAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
                var link = await ReadLockedLinkAsync(connection, transaction, tenantId, linkId, cancellationToken).ConfigureAwait(false) ?? throw LinkChanged();
                var moved = await ExecuteAsync(
                    connection, transaction,
                    @"UPDATE connectors.ProjectConnectionLinkRevisions SET Status = @S, DecidedBy = @U, DecidedAt = SYSUTCDATETIME(), DecisionComment = @K
                       WHERE RevisionId = @R AND TenantId = @T AND Status = N'Pending';",
                    cancellationToken, ("@S", status), ("@U", userId), ("@K", comment), ("@R", revisionId), ("@T", tenantId)).ConfigureAwait(false);
                if (moved != 1)
                {
                    throw AlreadyDecided();
                }

                if (link.Approved is null && !link.Removed)
                {
                    await ExecuteAsync(
                        connection, transaction,
                        "UPDATE connectors.ProjectConnectionLinks SET RemovedBy = @U, RemovedAt = SYSUTCDATETIME() WHERE LinkId = @L AND TenantId = @T AND RemovedAt IS NULL;",
                        cancellationToken, ("@U", userId), ("@L", linkId), ("@T", tenantId)).ConfigureAwait(false);
                }

                return 0;
            },
            cancellationToken);

    /// <summary>Inserts one Pending revision and its operation rows.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="linkId">The link.</param>
    /// <param name="revisionId">The new revision.</param>
    /// <param name="number">The revision number.</param>
    /// <param name="changeKind">The change kind.</param>
    /// <param name="userId">The requester.</param>
    /// <param name="asset">The login, or null.</param>
    /// <param name="dataScope">All or Selected.</param>
    /// <param name="keys">The operation keys.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal static async Task InsertRevisionAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid linkId, Guid revisionId, int number, string changeKind, Guid userId, LinkAssetFacts? asset,
        string dataScope, IReadOnlyList<string> keys, bool allowSend, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection, transaction,
            @"INSERT INTO connectors.ProjectConnectionLinkRevisions
                (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy, AllowSend)
              VALUES (@R, @L, @T, @N, @K, N'Pending', @A, @Ty, @S, @D, @U, @Send);",
            cancellationToken, ("@R", revisionId), ("@L", linkId), ("@T", tenantId), ("@N", number), ("@K", changeKind), ("@A", asset?.AssetId), ("@Ty", asset?.TargetType),
            ("@S", asset?.ScopeName), ("@D", dataScope), ("@U", userId), ("@Send", allowSend)).ConfigureAwait(false);
        if (dataScope == ProjectLinkRules.DataScopeSelected)
        {
            foreach (var key in keys)
            {
                await ExecuteAsync(
                    connection, transaction,
                    "INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, @K);",
                    cancellationToken, ("@R", revisionId), ("@T", tenantId), ("@K", key)).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Locks the connection row of a link revision (UPDLOCK, HOLDLOCK) so the approval reads the destination and evidence under the same lock order as the login check insert.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="revisionId">The link revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>Steps: 1. Find the connection id of the revision's link with a plain read (none: nothing to lock, the later steps give the 404). 2. Lock that Connections row. Every other path locks the connection before any link row, so no inversion.</remarks>
    private static async Task LockConnectionOfRevisionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        object? connectionId;
        await using (var find = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT l.ConnectionId FROM connectors.ProjectConnectionLinkRevisions r
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = r.LinkId AND l.TenantId = r.TenantId
              WHERE r.RevisionId = @R AND r.TenantId = @T;",
            ("@R", revisionId), ("@T", tenantId)))
        {
            connectionId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        if (connectionId is Guid id)
        {
            await using var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT ConnectionId FROM connectors.Connections WITH (UPDLOCK, HOLDLOCK) WHERE ConnectionId = @C AND TenantId = @T;",
                ("@C", id), ("@T", tenantId));
            await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Locks a revision row (UPDLOCK) and returns its link id; a missing revision is the same 404.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The link id.</returns>
    private static async Task<Guid> LockRevisionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, "SELECT LinkId FROM connectors.ProjectConnectionLinkRevisions WITH (UPDLOCK, HOLDLOCK) WHERE RevisionId = @R AND TenantId = @T;", ("@R", revisionId), ("@T", tenantId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid linkId ? linkId : throw ProjectConnectionLinkException.TargetNotFound();
    }

    /// <summary>Locks a link row (UPDLOCK, HOLDLOCK) and reads its approved pointer and removal.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="linkId">The link.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pointer and whether the link is removed, or null when the link is missing.</returns>
    private static async Task<(Guid? Approved, bool Removed)?> ReadLockedLinkAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid linkId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, "SELECT ApprovedRevisionId, RemovedAt FROM connectors.ProjectConnectionLinks WITH (UPDLOCK, HOLDLOCK) WHERE LinkId = @L AND TenantId = @T;", ("@L", linkId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (reader.IsDBNull(0) ? null : reader.GetGuid(0), !reader.IsDBNull(1)) : null;
    }

    /// <summary>Reads a connection's facts inside or outside a transaction.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts, or null.</returns>
    private static async Task<LinkConnectionFacts?> ReadConnectionAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, ConnectionFactsSql, ("@T", tenantId), ("@C", connectionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var type = ConnectionTypeKeys.For(reader.GetString(2), reader.GetString(3));
        var destination = Destination(Text(reader, 9), Text(reader, 10), reader.IsDBNull(11) ? null : reader.GetInt32(11), Text(reader, 12), Text(reader, 13), Text(reader, 14));
        var facts = new LinkConnectionFacts(
            reader.GetGuid(0), reader.GetString(1), type, !reader.IsDBNull(4), !reader.IsDBNull(5), Text(reader, 6), Text(reader, 7), Text(reader, 8), destination, MailboxCanSend: !reader.IsDBNull(15) && reader.GetBoolean(15));
        await reader.DisposeAsync().ConfigureAwait(false);

        // SE-A03: pairs of Superseded and Discarded revisions that are not the Active pair (a login the connection replaced).
        var prior = new List<(string TargetType, string ScopeName)>();
        await using (var priorCommand = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT DISTINCT r.CredentialTargetType, r.CredentialScopeName FROM connectors.ConnectionRevisions r
              WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.Status IN (N'Superseded', N'Discarded') AND r.CredentialTargetType IS NOT NULL AND r.CredentialScopeName IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM connectors.Connections c JOIN connectors.ConnectionRevisions a ON a.RevisionId = c.ActiveRevisionId AND a.TenantId = c.TenantId
                                WHERE c.TenantId = @T AND c.ConnectionId = @C
                                  AND a.CredentialTargetType COLLATE Latin1_General_CI_AS = r.CredentialTargetType COLLATE Latin1_General_CI_AS
                                  AND a.CredentialScopeName COLLATE Latin1_General_CI_AS = r.CredentialScopeName COLLATE Latin1_General_CI_AS);",
            ("@T", tenantId), ("@C", connectionId)))
        await using (var priorReader = await priorCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await priorReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                prior.Add((priorReader.GetString(0), priorReader.GetString(1)));
            }
        }

        return prior.Count == 0 ? facts : facts with { PriorPairs = prior };
    }

    /// <summary>Reads a Credential asset's facts.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="assetId">The asset.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts, or null.</returns>
    private static async Task<LinkAssetFacts?> ReadAssetAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid assetId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, AssetSql + " AND AssetId = @A;", ("@T", tenantId), ("@A", assetId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? AssetOf(reader) : null;
    }

    /// <summary>Reads the tenant scope registry for a pair.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Whether registered, and for which project.</returns>
    private static async Task<ScopeRegistrationFacts> ReadScopeAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, "SELECT TOP (1) ProjectId FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = @Ty AND ScopeName = @S;",
            ("@T", tenantId), ("@Ty", targetType), ("@S", scopeName));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new ScopeRegistrationFacts(true, reader.IsDBNull(0) ? null : reader.GetGuid(0)) : new ScopeRegistrationFacts(false, null);
    }

    /// <summary>Reads the operations of the connection's latest Published definition version.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The operations (empty when none).</returns>
    private static async Task<IReadOnlyList<ConnectionOperation>> ReadOperationsAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT TOP (1) v.ManifestJson FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitionVersions v ON v.DefinitionId = c.DefinitionId AND v.TenantId = c.TenantId
              WHERE c.TenantId = @T AND c.ConnectionId = @C AND v.Status = N'Published' ORDER BY v.VersionNumber DESC;",
            ("@T", tenantId), ("@C", connectionId));
        return LinkOperationReader.Read(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string);
    }

    /// <summary>Reads links by a constant WHERE fragment, with their Approved and Pending revisions.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="where">A constant SQL fragment starting with AND, chosen by this code.</param>
    /// <param name="parameters">The parameters of the fragment (always including @T).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The links.</returns>
    private static async Task<IReadOnlyList<LinkRecord>> ReadLinksAsync(
        SqlConnection connection, SqlTransaction? transaction, string where, (string Name, object? Value)[] parameters, CancellationToken cancellationToken)
    {
        var heads = new List<(Guid LinkId, Guid TenantId, Guid ConnectionId, string ConnectionName, string TypeKey, Guid? ProjectId, string? ProjectName, string Origin, Guid? Approved, DateTime CreatedAt, DateTime? RemovedAt)>();
        await using (var command = SqlCatalogSupport.Command(connection, transaction, LinkSql + where + ";", parameters))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                heads.Add((
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), ConnectionTypeKeys.For(reader.GetString(4), reader.GetString(5)),
                    reader.IsDBNull(6) ? null : reader.GetGuid(6), Text(reader, 7), reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.GetDateTime(10),
                    reader.IsDBNull(11) ? null : reader.GetDateTime(11)));
            }
        }

        var tenantId = (Guid)parameters.First(p => p.Name == "@T").Value!;
        var revisions = new Dictionary<Guid, List<LinkRevisionRecord>>();
        if (heads.Count > 0)
        {
            var list = ParameterList("k", heads.Select(h => (object?)h.LinkId).ToList(), out var keyParameters);
            var rows = await ReadRevisionsAsync(
                connection, transaction,
                " AND r.LinkId IN (" + list + @") AND (r.Status = N'Pending' OR EXISTS (SELECT 1 FROM connectors.ProjectConnectionLinks lk WHERE lk.LinkId = r.LinkId AND lk.ApprovedRevisionId = r.RevisionId))",
                keyParameters.Append(("@T", (object?)tenantId)).ToArray(), cancellationToken).ConfigureAwait(false);
            foreach (var row in rows)
            {
                if (!revisions.TryGetValue(row.LinkId, out var bucket))
                {
                    bucket = new List<LinkRevisionRecord>();
                    revisions[row.LinkId] = bucket;
                }

                bucket.Add(row);
            }
        }

        // Approved revisions carry their operation keys (the link rows list them).
        var approvedIds = revisions.Values.SelectMany(v => v).Where(r => r.DataScope == ProjectLinkRules.DataScopeSelected && heads.Any(h => h.Approved == r.RevisionId)).Select(r => r.RevisionId).ToList();
        if (approvedIds.Count > 0)
        {
            var idList = ParameterList("o", approvedIds.Cast<object?>().ToList(), out var idParameters);
            var byRevision = new Dictionary<Guid, List<string>>();
            await using (var keyCommand = SqlCatalogSupport.Command(
                connection, transaction, "SELECT RevisionId, OperationKey FROM connectors.ProjectConnectionLinkOperations WHERE TenantId = @T AND RevisionId IN (" + idList + ") ORDER BY OperationKey;",
                idParameters.Append(("@T", (object?)tenantId)).ToArray()))
            await using (var keyReader = await keyCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await keyReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = keyReader.GetGuid(0);
                    if (!byRevision.TryGetValue(id, out var bucket))
                    {
                        bucket = new List<string>();
                        byRevision[id] = bucket;
                    }

                    bucket.Add(keyReader.GetString(1));
                }
            }

            foreach (var linkRevisions in revisions.Values)
            {
                for (var i = 0; i < linkRevisions.Count; i++)
                {
                    if (byRevision.TryGetValue(linkRevisions[i].RevisionId, out var keys) && heads.Any(h => h.Approved == linkRevisions[i].RevisionId))
                    {
                        linkRevisions[i] = linkRevisions[i] with { OperationKeys = keys };
                    }
                }
            }
        }

        return heads.Select(h =>
        {
            revisions.TryGetValue(h.LinkId, out var own);
            return new LinkRecord(
                h.LinkId, h.TenantId, h.ConnectionId, h.ConnectionName, h.TypeKey, h.ProjectId, h.ProjectName, h.Origin, h.Approved, h.CreatedAt, h.RemovedAt,
                own?.FirstOrDefault(r => r.RevisionId == h.Approved), own?.FirstOrDefault(r => r.Status == ProjectLinkRules.StatusPending));
        }).ToList();
    }

    /// <summary>Reads one revision with its link and operation keys.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The detail, or null.</returns>
    private static async Task<LinkRevisionDetail?> ReadDetailAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        var revision = (await ReadRevisionsAsync(connection, transaction, " AND r.RevisionId = @R", new[] { ("@T", (object?)tenantId), ("@R", revisionId) }, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (revision is null)
        {
            return null;
        }

        var link = (await ReadLinksAsync(connection, transaction, " AND l.LinkId = @L", new[] { ("@T", (object?)tenantId), ("@L", revision.LinkId) }, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
        if (link is null)
        {
            return null;
        }

        var keys = new List<string>();
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, "SELECT OperationKey FROM connectors.ProjectConnectionLinkOperations WHERE RevisionId = @R AND TenantId = @T ORDER BY OperationKey;", ("@R", revisionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            keys.Add(reader.GetString(0));
        }

        return new LinkRevisionDetail(link, revision, keys);
    }

    /// <summary>Reads revision rows by a constant WHERE fragment.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="where">A constant SQL fragment starting with AND.</param>
    /// <param name="parameters">The parameters (including @T).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The revisions.</returns>
    private static async Task<IReadOnlyList<LinkRevisionRecord>> ReadRevisionsAsync(
        SqlConnection connection, SqlTransaction? transaction, string where, (string Name, object? Value)[] parameters, CancellationToken cancellationToken)
    {
        var list = new List<LinkRevisionRecord>();
        await using var command = SqlCatalogSupport.Command(connection, transaction, RevisionSql + where + " ORDER BY r.RevisionNumber;", parameters);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new LinkRevisionRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetGuid(5), Text(reader, 6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7), Text(reader, 8), Text(reader, 9), Text(reader, 10), reader.GetString(11), reader.GetInt32(12),
                reader.IsDBNull(13) ? null : reader.GetGuid(13), reader.GetDateTime(14), reader.IsDBNull(15) ? null : reader.GetGuid(15), reader.IsDBNull(16) ? null : reader.GetDateTime(16), null, reader.GetBoolean(17)));
        }

        return list;
    }

    /// <summary>Maps an asset row.</summary>
    /// <param name="reader">The reader positioned on the row (AssetId, Name, ProjectId, TargetType, ScopeName, Kind).</param>
    /// <returns>The facts.</returns>
    private static LinkAssetFacts AssetOf(SqlDataReader reader) =>
        new(reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.GetString(4), Text(reader, 5));

    /// <summary>Reads a nullable string column.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="ordinal">The column.</param>
    /// <returns>The text or null.</returns>
    private static string? Text(SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    /// <summary>The destination in plain words: "server, database db" for a relational connection, the IMAP server or Graph mailbox, else the base URL's host.</summary>
    /// <param name="baseUrl">The revision's base URL.</param>
    /// <param name="server">The relational server.</param>
    /// <param name="port">The relational port.</param>
    /// <param name="database">The relational database.</param>
    /// <param name="imapServer">The IMAP server.</param>
    /// <param name="mailboxAddress">The Graph mailbox address.</param>
    /// <returns>The words, or null when nothing is known.</returns>
    private static string? Destination(string? baseUrl, string? server, int? port, string? database, string? imapServer, string? mailboxAddress) =>
        server is not null && database is not null ? (port is null or 1433 ? server : server + ":" + port) + ", database " + database
        : imapServer is not null ? imapServer
        : mailboxAddress is not null ? mailboxAddress
        : ConnectionTypeKeys.HostTarget(baseUrl);

    /// <summary>Builds a "@k0, @k1" list and its parameters.</summary>
    /// <param name="prefix">The parameter name prefix.</param>
    /// <param name="values">The values.</param>
    /// <param name="parameters">The parameters to pass.</param>
    /// <returns>The comma separated parameter names.</returns>
    private static string ParameterList(string prefix, IReadOnlyList<object?> values, out (string Name, object? Value)[] parameters)
    {
        parameters = values.Select((v, i) => ("@" + prefix + i, v)).ToArray();
        return string.Join(", ", parameters.Select(p => p.Item1));
    }

    /// <summary>Executes a non-query inside a transaction.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="sql">Constant SQL.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="parameters">The parameters.</param>
    /// <returns>The rows affected.</returns>
    private static async Task<int> ExecuteAsync(SqlConnection connection, SqlTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, sql, parameters);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs work in a transaction, retrying only a deadlock victim, and translates the link SQL errors to coded refusals.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="work">The unit of work; safe to run again from the start.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The work's result.</returns>
    private async Task<T> InTransactionAsync<T>(Func<SqlConnection, SqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await work(connection, transaction).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (SqlException ex) when (attempt < 3 && ex.Number == 1205)
            {
                continue;
            }
            catch (SqlException ex) when (Translate(ex) is { } translated)
            {
                throw translated;
            }
        }
    }

    /// <summary>Maps a link SQL error to its coded refusal, or null for any other error.</summary>
    /// <param name="ex">The SQL error.</param>
    /// <returns>The refusal, or null.</returns>
    internal static ProjectConnectionLinkException? Translate(SqlException ex) => ex.Number switch
    {
        2601 or 2627 when ex.Message.Contains("UX_ProjectConnectionLinks_Live", StringComparison.Ordinal) => LinkExists(),
        2601 or 2627 when ex.Message.Contains("UX_ProjectConnectionLinkRevisions_OnePending", StringComparison.Ordinal) || ex.Message.Contains("UQ_ProjectConnectionLinkRevisions_Number", StringComparison.Ordinal) =>
            new("CHANGE_PENDING", 409, "This link already has a change waiting for approval. Withdraw it or wait for the decision."),
        2601 or 2627 when ex.Message.Contains("UX_ProjectConnectionLinkRevisions_OneApproved", StringComparison.Ordinal) => LinkChanged(),
        547 when ex.Message.Contains("CK_ProjectConnectionLinkRevisions_Decision", StringComparison.Ordinal) =>
            new("MAKER_CHECKER", 403, "You cannot approve or reject your own request. A different person with connectors.publish must decide it."),
        547 when ex.Message.Contains("FK_ProjectConnectionLinkRevisions_Asset", StringComparison.Ordinal) || ex.Message.Contains("FK_ProjectConnectionLinks_Project", StringComparison.Ordinal)
            || ex.Message.Contains("FK_ProjectConnectionLinks_Connection", StringComparison.Ordinal) => ProjectConnectionLinkException.TargetNotFound(),
        2601 or 2627 when ex.Message.Contains("UX_RelationalIntrospectionJobs_OneOpen", StringComparison.Ordinal) => Coded(LinkLoginRule.JobOpenCode),
        50554 or 50555 => Coded(LinkLoginRule.NotAvailableCode),
        50512 => ProjectConnectionLinkException.TargetNotFound(),
        // build-simple-approvals (migration 0085): the requester decided their own request while the tenant requires a second person.
        50526 => new("MAKER_CHECKER", 403, "You cannot approve or reject your own request. A different person with connectors.publish must decide it."),
        50510 => new("LINK_INVALID", 400, "The request could not be recorded as a pending link request."),
        50522 => AlreadyDecided(),
        50524 or 50531 or 50530 => new("DATA_SCOPE_INVALID", 400, "A link that lists operations needs at least one, and only while it is waiting for approval."),
        >= 50500 and <= 50529 => LinkChanged(),
        _ => null,
    };

    /// <summary>The 409 of a link that changed while the request was in flight.</summary>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException LinkChanged() =>
        new("LINK_CHANGED", 409, "This link, its connection or its login changed after the request was made. Reload and check it again.");

    /// <summary>The 409 of the loser of a race.</summary>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException AlreadyDecided() =>
        new("ALREADY_DECIDED", 409, "This request was already decided, withdrawn or removed.");

    /// <summary>The 409 of a second link for the same connection and project.</summary>
    /// <returns>The refusal.</returns>
    private static ProjectConnectionLinkException LinkExists() =>
        new("LINK_EXISTS", 409, "This project is already linked to this connection. Change its login or data instead.");
}
