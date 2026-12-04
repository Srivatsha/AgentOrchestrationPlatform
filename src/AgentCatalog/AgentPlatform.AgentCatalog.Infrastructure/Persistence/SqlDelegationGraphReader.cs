// File: SqlDelegationGraphReader.cs
// build-agents-as-tools (queue step 17.1b-1). SQL Server reads for the delegate pin graph (agents.AgentVersions, agents.AgentVersionDelegates, agents.AgentVersionTools and
// agents.AgentVersionCapabilities, migration 0086 and earlier). Every query filters by the caller's tenant through agents.Agents.TenantId, so another tenant's version is absent exactly like
// a missing one. The closure below some roots is walked in rounds in C# with a visited set (a recursive CTE cannot de-duplicate, so a loop in the data would run to its recursion limit); the walk
// stops at a node cap and fails closed. Reads only: no write, no secret, no prompt (a node holds names, schemas, ids and flags). All SQL is parameterized; the only spliced text is a generated
// parameter NAME list.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads agent versions and their delegate pin graph from SQL Server.</summary>
public sealed class SqlDelegationGraphReader : IDelegationGraphReader
{
    /// <summary>Ids per IN list (SQL Server allows about 2,100 parameters per command).</summary>
    private const int ChunkSize = 500;

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    public SqlDelegationGraphReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    public async Task<IReadOnlyList<DelegationNode>> LoadNodesAsync(Guid tenantId, IReadOnlyCollection<Guid> versionIds, CancellationToken cancellationToken)
    {
        if (versionIds.Count == 0)
        {
            return Array.Empty<DelegationNode>();
        }

        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await LoadNodesAsync(connection, tenantId, versionIds.Distinct().ToArray(), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Start with the roots as the frontier; keep a visited set.
    /// 2. Load the frontier's nodes (tenant-filtered) and collect their delegate ids that were not visited yet as the next frontier.
    /// 3. Stop when the frontier is empty; more than maxNodes loaded nodes throws DELEGATION_GRAPH_TOO_LARGE.
    /// </remarks>
    public async Task<IReadOnlyList<DelegationNode>> LoadClosureAsync(Guid tenantId, IReadOnlyCollection<Guid> rootIds, int maxNodes, CancellationToken cancellationToken)
    {
        var result = new List<DelegationNode>();
        var visited = new HashSet<Guid>(rootIds);
        var frontier = rootIds.Distinct().ToArray();
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        while (frontier.Length > 0)
        {
            var nodes = await LoadNodesAsync(connection, tenantId, frontier, cancellationToken).ConfigureAwait(false);
            result.AddRange(nodes);
            if (result.Count > maxNodes)
            {
                throw new AgentCatalogValidationException(DelegationCodes.GraphTooLarge, "The agents this agent may call reach too many other agents to check. Remove a pin.");
            }

            frontier = nodes.SelectMany(n => n.Delegates).Where(visited.Add).ToArray();
        }

        return result;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select the ids of published versions of non-archived agents in the tenant with both schemas non-blank, tenant-wide or in the project, ordered by name then newest version, capped.
    /// 2. Load those nodes and return them in that order.
    /// </remarks>
    public async Task<IReadOnlyList<DelegationNode>> ListCandidatesAsync(Guid tenantId, Guid? projectId, int maxRows, CancellationToken cancellationToken)
    {
        var ids = new List<Guid>();
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT TOP (@Max) av.AgentVersionId
              FROM agents.AgentVersions av
              INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
              WHERE a.TenantId = @T AND a.ArchivedAt IS NULL AND av.Status = 'Published'
                AND av.InputSchemaJson IS NOT NULL AND LEN(LTRIM(RTRIM(av.InputSchemaJson))) > 0
                AND av.OutputSchemaJson IS NOT NULL AND LEN(LTRIM(RTRIM(av.OutputSchemaJson))) > 0
                AND (a.ProjectId IS NULL OR a.ProjectId = @P)
              ORDER BY a.Name, av.VersionNumber DESC, av.AgentVersionId;",
            ("@T", tenantId), ("@P", projectId), ("@Max", maxRows)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                ids.Add(reader.GetGuid(0));
            }
        }

        var nodes = (await LoadNodesAsync(connection, tenantId, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(n => n.VersionId);
        return ids.Where(nodes.ContainsKey).Select(id => nodes[id]).ToArray();
    }

    /// <summary>Loads nodes for the given ids on an open connection, in chunks.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The tenant filter.</param>
    /// <param name="ids">The version ids (distinct).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The nodes found in the tenant.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each chunk read the version rows (with the agent's name, description, project, archived flag, the write-tool flag).
    /// 2. Read the delegate pins and the capability declarations of the chunk and attach them.
    /// The CanAskPerson hook is false for every node today: no tool, capability or step type in the catalog can ask a person yet; the Application rule refuses a node that sets it.
    /// </remarks>
    private static async Task<IReadOnlyList<DelegationNode>> LoadNodesAsync(
        Microsoft.Data.SqlClient.SqlConnection connection, Guid tenantId, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var result = new List<DelegationNode>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var (names, idParameters) = SqlCatalogSupport.InList("v", chunk);
            var rows = new List<(Guid Id, Guid AgentId, Guid? ProjectId, string Name, string? Description, int Number, DefinitionStatus Status, bool Archived, string Kind, string? Input, string? Output, bool WriteTool)>();
            await using (var command = SqlCatalogSupport.Command(
                connection, null,
                $@"SELECT av.AgentVersionId, av.AgentId, a.ProjectId, a.Name, a.Description, av.VersionNumber, av.Status,
                          CASE WHEN a.ArchivedAt IS NULL THEN 0 ELSE 1 END, av.Kind, av.InputSchemaJson, av.OutputSchemaJson,
                          CASE WHEN EXISTS (SELECT 1 FROM agents.AgentVersionTools t
                                            INNER JOIN agents.ToolVersions tv ON tv.ToolVersionId = t.ToolVersionId
                                            WHERE t.AgentVersionId = av.AgentVersionId AND tv.SideEffect = 'Write') THEN 1 ELSE 0 END
                   FROM agents.AgentVersions av
                   INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
                   WHERE a.TenantId = @T AND av.AgentVersionId IN ({names});",
                idParameters.Append(("@T", (object?)tenantId)).ToArray()))
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add((
                        reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                        reader.GetInt32(5), Enum.Parse<DefinitionStatus>(reader.GetString(6)), reader.GetInt32(7) == 1, reader.GetString(8),
                        reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.GetInt32(11) == 1));
                }
            }

            var pins = new Dictionary<Guid, List<Guid>>();
            var (pinNames, pinParameters) = SqlCatalogSupport.InList("p", chunk);
            await using (var pinCommand = SqlCatalogSupport.Command(
                connection, null,
                $"SELECT AgentVersionId, DelegateAgentVersionId FROM agents.AgentVersionDelegates WHERE AgentVersionId IN ({pinNames}) ORDER BY DelegateAgentVersionId;", pinParameters))
            await using (var pinReader = await pinCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await pinReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var owner = pinReader.GetGuid(0);
                    if (!pins.TryGetValue(owner, out var list))
                    {
                        pins[owner] = list = new List<Guid>();
                    }

                    list.Add(pinReader.GetGuid(1));
                }
            }

            var declared = new Dictionary<Guid, List<CapabilityDeclaration>>();
            var (capNames, capParameters) = SqlCatalogSupport.InList("c", chunk);
            await using (var capCommand = SqlCatalogSupport.Command(
                connection, null,
                $"SELECT AgentVersionId, CapabilityKey, ConnectionId, AllowedOperations, SecureTextAssetName FROM agents.AgentVersionCapabilities WHERE AgentVersionId IN ({capNames});", capParameters))
            await using (var capReader = await capCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                while (await capReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var owner = capReader.GetGuid(0);
                    if (!declared.TryGetValue(owner, out var list))
                    {
                        declared[owner] = list = new List<CapabilityDeclaration>();
                    }

                    list.Add(new CapabilityDeclaration(
                        capReader.GetString(1), capReader.IsDBNull(2) ? null : capReader.GetGuid(2),
                        System.Text.Json.JsonSerializer.Deserialize<string[]>(capReader.GetString(3)) ?? Array.Empty<string>(),
                        capReader.IsDBNull(4) ? null : capReader.GetString(4)));
                }
            }

            result.AddRange(rows.Select(r => new DelegationNode(
                r.Id, r.AgentId, r.ProjectId, r.Name, r.Description, r.Number, r.Status, r.Archived, r.Kind, r.Input, r.Output,
                pins.TryGetValue(r.Id, out var delegateIds) ? delegateIds : new List<Guid>(), r.WriteTool,
                declared.TryGetValue(r.Id, out var capabilities) ? capabilities : new List<CapabilityDeclaration>())));
        }

        return result;
    }
}
