// File: SqlAgentCatalogStore.cs
// SQL Server persistence for agents, agent versions and their tool links (agents.Agents,
// agents.AgentVersions, agents.AgentVersionTools, and the capability declarations agents.AgentVersionCapabilities of build-capabilities-17a, replaced with the draft on every save and frozen on publish by a trigger). Every query filters by the caller's tenant (through
// agents.Agents.TenantId), so another tenant's agent or version is absent exactly like a missing one.
// Writes run in one transaction under an UPDLOCK on the parent agent row: concurrent saves and
// publishes for one agent are serialized, so there is one draft per agent, version numbers cannot
// collide (UNIQUE (AgentId, VersionNumber) and the one-draft filtered index remain as backstops and a
// lost race is retried), and the content validated at publish is the content published.
// Publish also compares the caller's expected row version (what the reviewer saw) with the locked
// draft's current one, inside the same transaction and after the lock, so a changed draft is refused
// (409) and nothing is written.
// A Published version is also protected by SQL triggers (0033_Agents_SchemaAndTables.sql), so nothing
// that bypasses this class can change one.
// build-agents-as-tools (migration 0086): the version's Kind (agents.AgentVersions.Kind, frozen once Published) and its delegate pins (agents.AgentVersionDelegates, replaced with the draft when a
// list is given, kept when null, changed one at a time by Add/RemoveDelegateAsync, frozen on publish by a trigger).
// An agent draft may only pin Published tool versions (owner decision 2026-11-11), so what an agent's
// reviewer sees cannot change underneath them; SQL still refuses publishing an agent with a Draft pin.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Agent catalog persistence over SQL Server.</summary>
public sealed class SqlAgentCatalogStore : IAgentCatalogStore
{
    private const string VersionSelect = @"
        SELECT av.AgentVersionId, av.AgentId, a.ProjectId, a.Name, av.VersionNumber, av.Status, av.SystemInstructions,
               av.ModelAlias, av.MaxIterations, av.MaxContextTokens, av.AuthoredBy, av.PublishedBy, av.CreatedAt, av.PublishedAt,
               av.[RowVersion], CASE WHEN a.ArchivedAt IS NULL THEN 0 ELSE 1 END,
               av.MaxToolCallsPerResponse, av.MaxToolCallsPerNode, av.InputSchemaJson, av.OutputSchemaJson, av.ToolResultWindow, av.Kind
        FROM agents.AgentVersions av
        INNER JOIN agents.Agents a ON a.AgentId = av.AgentId";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    public SqlAgentCatalogStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    public async Task<AgentVersionDefinition?> FindVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var versions = await ReadVersionsAsync(
            connection, null, "WHERE a.TenantId = @T AND av.AgentVersionId = @V", cancellationToken,
            ("@T", tenantId), ("@V", agentVersionId)).ConfigureAwait(false);
        return versions.FirstOrDefault();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadSummariesAsync(
            connection,
            "WHERE a.TenantId = @T AND a.ArchivedAt IS NULL AND (@P IS NULL OR a.ProjectId = @P OR a.ProjectId IS NULL)",
            cancellationToken,
            ("@T", tenantId), ("@P", projectId)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Use the same tenant, archived and project WHERE clause as <see cref="ListAsync"/>.
    /// 2. Count the matching rows with that clause.
    /// 3. Read one page with ORDER BY name, created, id and OFFSET/FETCH.
    /// </remarks>
    public async Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken)
    {
        const string where = "WHERE a.TenantId = @T AND a.ArchivedAt IS NULL AND (@P IS NULL OR a.ProjectId = @P OR a.ProjectId IS NULL)";
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var count = SqlCatalogSupport.Command(connection, null, "SELECT COUNT(*) FROM agents.Agents a " + where, ("@T", tenantId), ("@P", projectId));
        var total = (int)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
        var size = Math.Clamp(pageSize, 1, 100);
        var offset = (int)Math.Min((long)(Math.Max(page, 1) - 1) * size, int.MaxValue);
        var items = await ReadSummariesCoreAsync(connection, where, (offset, size), cancellationToken, ("@T", tenantId), ("@P", projectId)).ConfigureAwait(false);
        return new CatalogPage<AgentSummary>(items, total);
    }

    /// <inheritdoc />
    public async Task<AgentDetail?> FindAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var summaries = await ReadSummariesAsync(
            connection, "WHERE a.TenantId = @T AND a.AgentId = @A", cancellationToken, ("@T", tenantId), ("@A", agentId)).ConfigureAwait(false);
        if (summaries.Count == 0)
        {
            return null;
        }

        var versions = await ReadVersionsAsync(
            connection, null, "WHERE a.TenantId = @T AND av.AgentId = @A", cancellationToken, ("@T", tenantId), ("@A", agentId)).ConfigureAwait(false);
        var intended = await ReadIntendedToolsAsync(connection, tenantId, agentId, cancellationToken).ConfigureAwait(false);
        return new AgentDetail(summaries[0], versions, intended);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IntendedTool>> FindIntendedToolsAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadIntendedToolsAsync(connection, tenantId, agentId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads an agent's intended tools with the status of each tool's newest version and its newest Published version.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="tenantId">The caller's tenant; the agent and the tool must both belong to it.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The non-archived intended tools ordered by name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Join agents.AgentTemplateTools to the agent (tenant filter) and to the tool (same tenant, not archived).
    /// 2. For each tool take the status of its highest version number, and the id of its highest Published version number.
    /// </remarks>
    private static async Task<IReadOnlyList<IntendedTool>> ReadIntendedToolsAsync(SqlConnection connection, Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT t.ToolId, t.Name,
                     (SELECT TOP (1) v.Status FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId ORDER BY v.VersionNumber DESC),
                     (SELECT TOP (1) v.ToolVersionId FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId AND v.Status = 'Published' ORDER BY v.VersionNumber DESC)
              FROM agents.AgentTemplateTools x
              INNER JOIN agents.Agents a ON a.AgentId = x.AgentId AND a.TenantId = @T
              INNER JOIN agents.Tools t ON t.ToolId = x.ToolId AND t.TenantId = @T AND t.ArchivedAt IS NULL
              WHERE x.AgentId = @A
              ORDER BY t.Name, t.ToolId;",
            ("@T", tenantId), ("@A", agentId));
        var result = new List<IntendedTool>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new IntendedTool(
                reader.GetGuid(0), reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3)));
        }

        return result;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require the agent in the caller's tenant (missing or foreign is not found).
    /// 2. Insert one row per tool that belongs to the same tenant and is not recorded yet (a foreign tool id is silently not written).
    /// </remarks>
    public Task AddTemplateToolsAsync(Guid tenantId, Guid agentId, IReadOnlyCollection<Guid> toolIds, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using (var exists = SqlCatalogSupport.Command(
                connection, transaction, "SELECT COUNT(*) FROM agents.Agents WHERE AgentId = @A AND TenantId = @T;", ("@A", agentId), ("@T", tenantId)))
            {
                if (Convert.ToInt32(await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
                {
                    throw new AgentCatalogNotFoundException();
                }
            }

            foreach (var toolId in toolIds.Distinct())
            {
                await using var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO agents.AgentTemplateTools (AgentId, ToolId)
                      SELECT @A, t.ToolId FROM agents.Tools t
                      WHERE t.ToolId = @Tool AND t.TenantId = @T
                        AND NOT EXISTS (SELECT 1 FROM agents.AgentTemplateTools x WHERE x.AgentId = @A AND x.ToolId = t.ToolId);",
                    ("@A", agentId), ("@Tool", toolId), ("@T", tenantId));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public async Task<Guid> InsertAgentAsync(Guid tenantId, Guid ownerUserId, CreateAgentRequest request, CancellationToken cancellationToken)
    {
        var agentId = Guid.NewGuid();
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "INSERT INTO agents.Agents (AgentId, TenantId, ProjectId, Name, Description, OwnerUserId) VALUES (@Id, @T, @P, @N, @D, @U);",
            ("@Id", agentId), ("@T", tenantId), ("@P", request.ProjectId), ("@N", request.Name), ("@D", request.Description), ("@U", ownerUserId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return agentId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the agent row (UPDLOCK, HOLDLOCK), filtered by tenant: none means not found; archived is a conflict.
    /// 2. Require every pinned tool version to exist in the tenant, to be tenant-wide or in the agent's own project,
    ///    to be Published, and to belong to a tool that is not archived (amended 2026-11-12), and write the tool-call caps (owner decision 2026-11-11 for Published): a Draft tool's content could change after the agent's
    ///    reviewer has seen it, so an agent may only pin immutable tool versions.
    /// 3. If a Draft exists, update it in place and set AuthoredBy to the caller (the LAST saver is the author);
    ///    otherwise insert the next version number as a new Draft.
    /// 4. Replace the draft's tool links.
    /// 5. Replace the draft's capability declarations (the writer already judged them; RequiresChecker is derived in SQL from ref.CapabilityOperations.IsWrite and secure text, and the SQL triggers repeat the tenant, connection and publish rules).
    /// </remarks>
    public Task<Guid> SaveDraftAsync(Guid tenantId, Guid agentId, Guid authorUserId, AgentDraft draft, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            Guid? agentProjectId;
            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT ProjectId, ArchivedAt FROM agents.Agents WITH (UPDLOCK, HOLDLOCK) WHERE AgentId = @A AND TenantId = @T;",
                ("@A", agentId), ("@T", tenantId)))
            await using (var reader = await lockCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new AgentCatalogNotFoundException();
                }

                agentProjectId = reader.IsDBNull(0) ? null : reader.GetGuid(0);
                if (!reader.IsDBNull(1))
                {
                    throw new AgentCatalogConflictException("The agent is archived.");
                }
            }

            var tools = await SqlToolCatalogStore.ReadVersionsByIdAsync(connection, transaction, tenantId, draft.ToolVersionIds, cancellationToken).ConfigureAwait(false);
            if (tools.Count != draft.ToolVersionIds.Count)
            {
                throw new AgentCatalogValidationException("One or more tool versions were not found.");
            }

            if (tools.Any(t => t.ProjectId is not null && t.ProjectId != agentProjectId))
            {
                throw new AgentCatalogValidationException("A tool scoped to another project cannot be used by this agent.");
            }

            if (tools.Any(t => t.Status != DefinitionStatus.Published))
            {
                throw new AgentCatalogValidationException("An agent can only use published tool versions. Publish the tool first.");
            }

            if (tools.Any(t => t.IsArchived))
            {
                throw new AgentCatalogValidationException("An archived tool cannot be added to an agent. Choose a current tool.");
            }

            if (tools.Any(t => ToolNameRule.IsResultToolName(t.ToolName)))
            {
                throw new AgentCatalogValidationException(
                    "TOOL_NAME_RESERVED", $"A tool named '{ToolNameRule.ReservedResultToolName}' cannot be added to an agent: the name is reserved for the built-in result tool.");
            }

            if (tools.FirstOrDefault(t => t.AvailabilityRefusalCode is not null) is { } unavailable)
            {
                throw new AgentCatalogValidationException(
                    unavailable.AvailabilityRefusalCode!,
                    $"A tool cannot be added to an agent: {unavailable.AvailabilityRefusalMessage}");
            }

            var perResponse = draft.MaxToolCallsPerResponse ?? throw new InvalidOperationException("The writer resolves the tool-call caps before the store is called.");
            var perNode = draft.MaxToolCallsPerNode ?? throw new InvalidOperationException("The writer resolves the tool-call caps before the store is called.");

            Guid? draftId;
            await using (var findDraft = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT AgentVersionId FROM agents.AgentVersions WHERE AgentId = @A AND Status = 'Draft';",
                ("@A", agentId)))
            {
                draftId = await findDraft.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
            }

            Guid versionId;
            if (draftId is { } existing)
            {
                versionId = existing;
                await using var update = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"UPDATE agents.AgentVersions
                      SET SystemInstructions = @I, ModelAlias = @M, MaxIterations = @MI, MaxContextTokens = @MC, AuthoredBy = @U,
                          MaxToolCallsPerResponse = @TR, MaxToolCallsPerNode = @TN,
                          InputSchemaJson = @IS, OutputSchemaJson = @OS, ToolResultWindow = @TW, Kind = ISNULL(@K, Kind)
                      WHERE AgentVersionId = @V AND Status = 'Draft';",
                    ("@I", draft.SystemInstructions), ("@M", draft.ModelAlias), ("@MI", draft.MaxIterations),
                    ("@MC", draft.MaxContextTokens), ("@U", authorUserId), ("@V", versionId), ("@TR", perResponse), ("@TN", perNode),
                    ("@IS", draft.InputSchemaJson), ("@OS", draft.OutputSchemaJson), ("@TW", draft.ToolResultWindow), ("@K", draft.Kind));
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using var clear = SqlCatalogSupport.Command(
                    connection, transaction, "DELETE FROM agents.AgentVersionTools WHERE AgentVersionId = @V;", ("@V", versionId));
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                await using var clearCapabilities = SqlCatalogSupport.Command(
                    connection, transaction, "DELETE FROM agents.AgentVersionCapabilities WHERE AgentVersionId = @V;", ("@V", versionId));
                await clearCapabilities.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                versionId = Guid.NewGuid();
                await using var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO agents.AgentVersions
                        (AgentVersionId, AgentId, VersionNumber, Status, SystemInstructions, ModelAlias, MaxIterations, MaxContextTokens, AuthoredBy,
                         MaxToolCallsPerResponse, MaxToolCallsPerNode, InputSchemaJson, OutputSchemaJson, ToolResultWindow, Kind)
                      SELECT @V, @A, ISNULL(MAX(VersionNumber), 0) + 1, 'Draft', @I, @M, @MI, @MC, @U, @TR, @TN, @IS, @OS, @TW,
                             ISNULL(@K, ISNULL((SELECT TOP (1) Kind FROM agents.AgentVersions WHERE AgentId = @A ORDER BY VersionNumber DESC), @DefaultK))
                      FROM agents.AgentVersions WHERE AgentId = @A;",
                    ("@V", versionId), ("@A", agentId), ("@I", draft.SystemInstructions), ("@M", draft.ModelAlias),
                    ("@MI", draft.MaxIterations), ("@MC", draft.MaxContextTokens), ("@U", authorUserId), ("@TR", perResponse), ("@TN", perNode),
                    ("@IS", draft.InputSchemaJson), ("@OS", draft.OutputSchemaJson), ("@TW", draft.ToolResultWindow), ("@K", draft.Kind), ("@DefaultK", AgentPlatform.AgentCatalog.Application.Delegation.AgentKinds.Reasoning));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

                // A new draft made from a published-only agent starts from the latest version: when the request leaves the pins unspecified (null) copy that version's
                // pins, as an in-place draft update would keep them. The copy is not a new decision: the pins were validated when added and the SQL triggers repeat the
                // tenant and published rules on this insert; a list in the request replaces them below through the writer's normal validation.
                if (draft.DelegateVersionIds is null)
                {
                    await using var copyPins = SqlCatalogSupport.Command(
                        connection, transaction,
                        @"INSERT INTO agents.AgentVersionDelegates (AgentVersionId, DelegateAgentVersionId)
                          SELECT @V, d.DelegateAgentVersionId
                          FROM agents.AgentVersionDelegates d
                          WHERE d.AgentVersionId = (SELECT TOP (1) AgentVersionId FROM agents.AgentVersions WHERE AgentId = @A AND AgentVersionId <> @V ORDER BY VersionNumber DESC);",
                        ("@V", versionId), ("@A", agentId));
                    await copyPins.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var toolVersionId in draft.ToolVersionIds)
            {
                await using var link = SqlCatalogSupport.Command(
                    connection, transaction,
                    "INSERT INTO agents.AgentVersionTools (AgentVersionId, ToolVersionId) VALUES (@V, @TV);",
                    ("@V", versionId), ("@TV", toolVersionId));
                await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Delegate pins (build-agents-as-tools): null keeps the draft's pins, a list replaces them. The writer judged them; SQL triggers repeat the tenant and published rules.
            if (draft.DelegateVersionIds is { } delegateIds)
            {
                await using var clearDelegates = SqlCatalogSupport.Command(
                    connection, transaction, "DELETE FROM agents.AgentVersionDelegates WHERE AgentVersionId = @V;", ("@V", versionId));
                await clearDelegates.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                foreach (var delegateId in delegateIds.Distinct())
                {
                    await using var pin = SqlCatalogSupport.Command(
                        connection, transaction,
                        "INSERT INTO agents.AgentVersionDelegates (AgentVersionId, DelegateAgentVersionId) VALUES (@V, @D);",
                        ("@V", versionId), ("@D", delegateId));
                    await pin.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var declaration in draft.Capabilities ?? Array.Empty<CapabilityDeclaration>())
            {
                await using var capability = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO agents.AgentVersionCapabilities (AgentVersionId, CapabilityKey, TenantId, ConnectionId, AllowedOperations, SecureTextAssetName, RequiresChecker)
                      VALUES (@V, @K, @T, @C, @O, @S,
                             CASE WHEN @S IS NOT NULL OR EXISTS (
                                 SELECT 1 FROM OPENJSON(@O) j
                                 WHERE NOT EXISTS (SELECT 1 FROM ref.CapabilityOperations co
                                                   WHERE co.CapabilityKey = @K AND co.OperationKey = j.[value] COLLATE Latin1_General_BIN2 AND co.IsWrite = 0))
                                  THEN 1 ELSE 0 END);",
                    ("@V", versionId), ("@K", declaration.CapabilityKey), ("@T", tenantId), ("@C", declaration.ConnectionId),
                    ("@O", System.Text.Json.JsonSerializer.Serialize(declaration.AllowedOperations)), ("@S", declaration.SecureTextAssetName));
                await capability.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return versionId;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Find the version's agent in the caller's tenant (missing or foreign = not found) and lock the agent row.
    /// 2. Reload the version and its pinned tool versions under the lock; an archived agent or a Published
    ///    version is a conflict.
    /// 3. Compare the expected row version with the locked draft's; a mismatch is a conflict and nothing is changed.
    /// 4. Run the caller's validation over exactly that content.
    /// 5. UPDATE to Published only while it is still a Draft; the SQL triggers repeat immutability, the
    ///    all-tools-published rule and both maker-checker rules.
    /// </remarks>
    public Task PublishAsync(
        Guid tenantId,
        Guid agentVersionId,
        Guid publisherUserId,
        byte[] expectedRowVersion,
        Action<AgentVersionDefinition, IReadOnlyList<ToolVersionDefinition>> validate,
        CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            Guid agentId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT a.AgentId FROM agents.AgentVersions av INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
                  WHERE av.AgentVersionId = @V AND a.TenantId = @T;",
                ("@V", agentVersionId), ("@T", tenantId)))
            {
                agentId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?
                    ?? throw new AgentCatalogNotFoundException();
            }

            bool archived;
            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END FROM agents.Agents WITH (UPDLOCK, HOLDLOCK) WHERE AgentId = @A;",
                ("@A", agentId)))
            {
                archived = Convert.ToInt32(await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
            }

            var version = (await ReadVersionsAsync(
                connection, transaction, "WHERE a.TenantId = @T AND av.AgentVersionId = @V", cancellationToken,
                ("@T", tenantId), ("@V", agentVersionId)).ConfigureAwait(false)).FirstOrDefault()
                ?? throw new AgentCatalogNotFoundException();
            if (archived)
            {
                throw new AgentCatalogConflictException("The agent is archived.");
            }

            if (version.Status != DefinitionStatus.Draft)
            {
                throw new AgentCatalogConflictException("This version is already published.");
            }

            if (!SqlCatalogSupport.RowVersionMatches(version.RowVersion, expectedRowVersion))
            {
                throw new AgentCatalogConflictException(SqlCatalogSupport.StaleVersionMessage);
            }

            var tools = await SqlToolCatalogStore.ReadVersionsByIdAsync(connection, transaction, tenantId, version.ToolVersionIds, cancellationToken).ConfigureAwait(false);
            validate(version, tools);

            await using var publish = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE agents.AgentVersions
                  SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME()
                  WHERE AgentVersionId = @V AND Status = 'Draft';",
                ("@U", publisherUserId), ("@V", agentVersionId));
            if (await publish.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new AgentCatalogConflictException("This version is already published.");
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc />
    public async Task ArchiveAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "UPDATE agents.Agents SET ArchivedAt = ISNULL(ArchivedAt, SYSUTCDATETIME()) WHERE AgentId = @A AND TenantId = @T;",
            ("@A", agentId), ("@T", tenantId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new AgentCatalogNotFoundException();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the agent row (UPDLOCK, HOLDLOCK) filtered by tenant: none means not found; archived is a conflict.
    /// 2. Work out the new values (null keeps; an empty description becomes NULL).
    /// 3. Update Name and Description only when they differ from the stored values (binary-exact comparison); nothing else is touched.
    /// </remarks>
    public Task UpdateAgentAsync(Guid tenantId, Guid agentId, string? name, string? description, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            string currentName;
            string? currentDescription;
            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT Name, Description, ArchivedAt FROM agents.Agents WITH (UPDLOCK, HOLDLOCK) WHERE AgentId = @A AND TenantId = @T;",
                ("@A", agentId), ("@T", tenantId)))
            await using (var reader = await lockCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new AgentCatalogNotFoundException();
                }

                currentName = reader.GetString(0);
                currentDescription = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (!reader.IsDBNull(2))
                {
                    throw new AgentCatalogConflictException("The agent is archived.");
                }
            }

            var newName = name ?? currentName;
            var newDescription = description is null ? currentDescription : (description.Length == 0 ? null : description);
            if (string.Equals(newName, currentName, StringComparison.Ordinal) && string.Equals(newDescription, currentDescription, StringComparison.Ordinal))
            {
                return true;
            }

            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE agents.Agents SET Name = @N, Description = @D WHERE AgentId = @A AND TenantId = @T;",
                ("@N", newName), ("@D", newDescription), ("@A", agentId), ("@T", tenantId));
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Lock the version's agent row (tenant-filtered; missing or foreign is not found; archived is a conflict) and require the version to be a Draft (a published version's pins are frozen: conflict).
    /// 2. Insert the pin when it is not there yet (SQL triggers refuse a draft, foreign or missing callee, a self-pin is a CHECK).
    /// 3. Touch the version row (AuthoredBy = the caller) so its row version changes: a publisher who reviewed the old content can no longer publish it.
    /// </remarks>
    public Task AddDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken) =>
        ChangeDelegateAsync(
            tenantId, agentVersionId, authorUserId,
            @"IF NOT EXISTS (SELECT 1 FROM agents.AgentVersionDelegates WHERE AgentVersionId = @V AND DelegateAgentVersionId = @D)
                  INSERT INTO agents.AgentVersionDelegates (AgentVersionId, DelegateAgentVersionId) VALUES (@V, @D);",
            delegateVersionId, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Same lock and Draft rule as <see cref="AddDelegateAsync"/>.
    /// 2. Delete the pin when present (removing a missing pin is fine).
    /// 3. Touch the version row so its row version changes.
    /// </remarks>
    public Task RemoveDelegateAsync(Guid tenantId, Guid agentVersionId, Guid delegateVersionId, Guid authorUserId, CancellationToken cancellationToken) =>
        ChangeDelegateAsync(
            tenantId, agentVersionId, authorUserId,
            "DELETE FROM agents.AgentVersionDelegates WHERE AgentVersionId = @V AND DelegateAgentVersionId = @D;",
            delegateVersionId, cancellationToken);

    /// <summary>Runs one pin change under the agent lock and touches the draft row.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="agentVersionId">The draft version.</param>
    /// <param name="authorUserId">The caller, who becomes the draft's author.</param>
    /// <param name="changeSql">The constant INSERT or DELETE using @V and @D.</param>
    /// <param name="delegateVersionId">The callee version (@D).</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the change and the touch are committed.</returns>
    private Task ChangeDelegateAsync(Guid tenantId, Guid agentVersionId, Guid authorUserId, string changeSql, Guid delegateVersionId, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            Guid agentId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT a.AgentId FROM agents.AgentVersions av INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
                  WHERE av.AgentVersionId = @V AND a.TenantId = @T;",
                ("@V", agentVersionId), ("@T", tenantId)))
            {
                agentId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid? ?? throw new AgentCatalogNotFoundException();
            }

            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END FROM agents.Agents WITH (UPDLOCK, HOLDLOCK) WHERE AgentId = @A;",
                ("@A", agentId)))
            {
                if (Convert.ToInt32(await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1)
                {
                    throw new AgentCatalogConflictException("The agent is archived.");
                }
            }

            await using (var status = SqlCatalogSupport.Command(
                connection, transaction, "SELECT Status FROM agents.AgentVersions WHERE AgentVersionId = @V;", ("@V", agentVersionId)))
            {
                if (!string.Equals(await status.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string, nameof(DefinitionStatus.Draft), StringComparison.Ordinal))
                {
                    throw new AgentCatalogConflictException("DELEGATES_FROZEN", "A published version's delegates cannot be changed. Save a new draft first.");
                }
            }

            await using (var change = SqlCatalogSupport.Command(connection, transaction, changeSql, ("@V", agentVersionId), ("@D", delegateVersionId)))
            {
                await change.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var touch = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE agents.AgentVersions SET AuthoredBy = @U WHERE AgentVersionId = @V AND Status = 'Draft';",
                ("@U", authorUserId), ("@V", agentVersionId));
            await touch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    /// <summary>Reads versions matching a constant WHERE fragment, then their tool links, on an existing connection.</summary>
    private static async Task<IReadOnlyList<AgentVersionDefinition>> ReadVersionsAsync(
        SqlConnection connection, SqlTransaction? transaction, string whereClause, CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        var rows = new List<(Guid Id, Guid AgentId, Guid? ProjectId, string Name, int Number, DefinitionStatus Status, string Instructions, string? Alias, int MaxIterations, int MaxContext, Guid Author, Guid? Publisher, DateTime Created, DateTime? PublishedAt, string RowVersion, bool Archived, int ToolCallsPerResponse, int ToolCallsPerNode, string? InputSchema, string? OutputSchema, int? ToolResultWindow, string Kind)>();
        await using (var command = SqlCatalogSupport.Command(connection, transaction, VersionSelect + " " + whereClause + " ORDER BY av.AgentId, av.VersionNumber", parameters))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add((
                    reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4),
                    Enum.Parse<DefinitionStatus>(reader.GetString(5)), reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetInt32(8), reader.GetInt32(9), reader.GetGuid(10), reader.IsDBNull(11) ? null : reader.GetGuid(11),
                    reader.GetDateTime(12), reader.IsDBNull(13) ? null : reader.GetDateTime(13),
                    RowVersionToken.Format((byte[])reader.GetValue(14)), reader.GetInt32(15) == 1,
                    reader.GetInt32(16), reader.GetInt32(17),
                    reader.IsDBNull(18) ? null : reader.GetString(18), reader.IsDBNull(19) ? null : reader.GetString(19),
                    reader.IsDBNull(20) ? null : reader.GetInt32(20), reader.GetString(21)));
            }
        }

        var delegates = new Dictionary<Guid, List<Guid>>();
        if (rows.Count > 0)
        {
            var (names, idParameters) = SqlCatalogSupport.InList("d", rows.Select(r => r.Id).ToArray());
            await using var delegateCommand = SqlCatalogSupport.Command(
                connection, transaction,
                $"SELECT AgentVersionId, DelegateAgentVersionId FROM agents.AgentVersionDelegates WHERE AgentVersionId IN ({names}) ORDER BY DelegateAgentVersionId;",
                idParameters);
            await using var delegateReader = await delegateCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await delegateReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var versionId = delegateReader.GetGuid(0);
                if (!delegates.TryGetValue(versionId, out var list))
                {
                    delegates[versionId] = list = new List<Guid>();
                }

                list.Add(delegateReader.GetGuid(1));
            }
        }

        var links = new Dictionary<Guid, List<Guid>>();
        if (rows.Count > 0)
        {
            var (names, idParameters) = SqlCatalogSupport.InList("l", rows.Select(r => r.Id).ToArray());
            await using var linkCommand = SqlCatalogSupport.Command(
                connection, transaction,
                $"SELECT AgentVersionId, ToolVersionId FROM agents.AgentVersionTools WHERE AgentVersionId IN ({names}) ORDER BY ToolVersionId;",
                idParameters);
            await using var linkReader = await linkCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await linkReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var versionId = linkReader.GetGuid(0);
                if (!links.TryGetValue(versionId, out var list))
                {
                    links[versionId] = list = new List<Guid>();
                }

                list.Add(linkReader.GetGuid(1));
            }
        }

        var declared = new Dictionary<Guid, List<CapabilityDeclaration>>();
        if (rows.Count > 0)
        {
            var (names, idParameters) = SqlCatalogSupport.InList("c", rows.Select(r => r.Id).ToArray());
            await using var capabilityCommand = SqlCatalogSupport.Command(
                connection, transaction,
                $"SELECT AgentVersionId, CapabilityKey, ConnectionId, AllowedOperations, SecureTextAssetName, RequiresChecker FROM agents.AgentVersionCapabilities WHERE AgentVersionId IN ({names}) ORDER BY CapabilityKey;",
                idParameters);
            await using var capabilityReader = await capabilityCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await capabilityReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var versionId = capabilityReader.GetGuid(0);
                if (!declared.TryGetValue(versionId, out var list))
                {
                    declared[versionId] = list = new List<CapabilityDeclaration>();
                }

                list.Add(new CapabilityDeclaration(
                    capabilityReader.GetString(1),
                    capabilityReader.IsDBNull(2) ? null : capabilityReader.GetGuid(2),
                    System.Text.Json.JsonSerializer.Deserialize<string[]>(capabilityReader.GetString(3)) ?? Array.Empty<string>(),
                    capabilityReader.IsDBNull(4) ? null : capabilityReader.GetString(4))
                {
                    RequiresChecker = capabilityReader.GetBoolean(5),
                });
            }
        }

        return rows.Select(r => new AgentVersionDefinition(
            r.Id, r.AgentId, r.ProjectId, r.Name, r.Number, r.Status, r.Instructions, r.Alias, r.MaxIterations, r.MaxContext,
            r.Author, r.Publisher, r.Created, r.PublishedAt,
            links.TryGetValue(r.Id, out var toolIds) ? toolIds : new List<Guid>(), r.RowVersion, r.Archived,
            r.ToolCallsPerResponse, r.ToolCallsPerNode, r.InputSchema, r.OutputSchema, r.ToolResultWindow,
            declared.TryGetValue(r.Id, out var capabilities) ? capabilities : new List<CapabilityDeclaration>(),
            r.Kind, delegates.TryGetValue(r.Id, out var delegateIds) ? delegateIds : new List<Guid>())).ToList();
    }

    /// <summary>Reads agent summaries (latest, draft and latest-published version info) matching a constant WHERE fragment.</summary>
    private static Task<IReadOnlyList<AgentSummary>> ReadSummariesAsync(
        SqlConnection connection, string whereClause, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        ReadSummariesCoreAsync(connection, whereClause, null, cancellationToken, parameters);

    /// <summary>Reads agent summaries; with <paramref name="page"/> given, only that OFFSET/FETCH window of the ordered rows.</summary>
    private static async Task<IReadOnlyList<AgentSummary>> ReadSummariesCoreAsync(
        SqlConnection connection, string whereClause, (int Offset, int Size)? page, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var paging = page is { } p ? $" OFFSET {p.Offset} ROWS FETCH NEXT {p.Size} ROWS ONLY" : string.Empty;
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT a.AgentId, a.ProjectId, a.Name, a.Description, a.OwnerUserId, a.CreatedAt,
                     (SELECT MAX(v.VersionNumber) FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId),
                     (SELECT TOP 1 v.AgentVersionId FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId AND v.Status = 'Draft'),
                     (SELECT TOP 1 v.AgentVersionId FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId AND v.Status = 'Published' ORDER BY v.VersionNumber DESC),
                     (SELECT MAX(v.VersionNumber) FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId AND v.Status = 'Published'),
                     p.Name, u.DisplayName, a.ArchivedAt,
                     (SELECT TOP 1 v.Kind FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId ORDER BY v.VersionNumber DESC),
                     (SELECT COUNT(*) FROM agents.AgentVersionDelegates d WHERE d.AgentVersionId =
                         (SELECT TOP 1 v.AgentVersionId FROM agents.AgentVersions v WHERE v.AgentId = a.AgentId ORDER BY v.VersionNumber DESC))
              FROM agents.Agents a
              LEFT JOIN projects.Projects p ON p.ProjectId = a.ProjectId AND p.TenantId = a.TenantId
              LEFT JOIN tenancy.Users u ON u.UserId = a.OwnerUserId " + whereClause + " ORDER BY a.Name, a.CreatedAt, a.AgentId" + paging,
            parameters);
        var list = new List<AgentSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new AgentSummary(
                reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetGuid(4), reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.IsDBNull(8) ? null : reader.GetGuid(8), reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.IsDBNull(12) ? null : reader.GetDateTime(12),
                reader.IsDBNull(13) ? null : reader.GetString(13), reader.GetInt32(14)));
        }

        return list;
    }
}
