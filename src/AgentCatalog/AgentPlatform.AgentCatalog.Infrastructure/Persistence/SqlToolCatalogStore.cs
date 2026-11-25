// File: SqlToolCatalogStore.cs
// SQL Server persistence for tools and tool versions (agents.Tools, agents.ToolVersions). Every query
// filters by the caller's tenant (through agents.Tools.TenantId), so another tenant's tool version is
// returned as absent exactly like a missing one. Writes run in one transaction under an UPDLOCK on the
// parent tool row, so concurrent saves for one tool are serialized: one draft per tool, and version
// numbers cannot collide (the UNIQUE (ToolId, VersionNumber) and the one-draft filtered index remain as
// backstops, and a lost race is retried). Publish compares the caller's expected row version under the
// lock and copies the tool's current name and description onto the version, so what the model sees for a
// Published version never changes with later edits to agents.Tools. No column can hold a secret: the table has a credential
// target type and scope name only. A browser tool's secure text names a Credential ASSET (build-destination-simplification deliverable 4); the store checks it against
// assets.Assets at save and again under the publish lock: the asset must exist in the tool's project or the shared (tenant) assets (project row wins), be a Credential asset,
// and point at the connection's credential pair. A missing, other-project or non-Credential asset is ONE answer (SECURE_TEXT_ASSET_NOT_FOUND).

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Tool catalog persistence over SQL Server.</summary>
public sealed class SqlToolCatalogStore : IToolCatalogStore
{
    // The effective operation is the stored key, else the connector's default (a constant from the Domain rule, not a value).
    private const string VersionSelect = @"
        SELECT tv.ToolVersionId, tv.ToolId, t.ProjectId,
               COALESCE(tv.CapturedToolName, t.Name), COALESCE(tv.CapturedToolDescription, t.Description), tv.VersionNumber, tv.Status,
               tv.ConnectorType, tv.OperationConfigJson, tv.InputSchemaJson, tv.SideEffect,
               tv.CredentialTargetType, tv.CredentialScopeName, tv.AuthoredBy, tv.PublishedBy, tv.CreatedAt, tv.PublishedAt,
               tv.[RowVersion], CASE WHEN t.ArchivedAt IS NULL THEN 0 ELSE 1 END,
               tv.ConnectorOperationKey, o.Status,
               CASE WHEN EXISTS (SELECT 1 FROM connectors.ConnectorOperations a
                              INNER JOIN connectors.ConnectorRegistry ar ON ar.ConnectorType = a.ConnectorType AND ar.TenantId IS NULL
                              WHERE a.ConnectorType = tv.ConnectorType AND a.Status = N'Available') THEN 1 ELSE 0 END,
               tv.ConnectorDefinitionVersionId, tv.ConnectionId, tv.DefinitionOperationKey, tv.MaxRecordsPerCall,
               CASE WHEN tv.ConnectionId IS NULL THEN NULL
                    WHEN dv.Status IN (N'Draft', N'Archived') THEN N'DEFINITION_VERSION_NOT_PUBLISHED'
                    WHEN dc.ArchivedAt IS NOT NULL THEN N'CONNECTION_ARCHIVED'
                    WHEN dr.RevisionId IS NULL THEN N'CONNECTION_NOT_ACTIVE'
                    WHEN ISNULL(dr.CredentialTargetType, N'') COLLATE Latin1_General_BIN2 <> ISNULL(tv.CredentialTargetType, N'') COLLATE Latin1_General_BIN2
                      OR ISNULL(dr.CredentialScopeName, N'') COLLATE Latin1_General_BIN2 <> ISNULL(tv.CredentialScopeName, N'') COLLATE Latin1_General_BIN2 THEN N'CONNECTION_CHANGED'
                    ELSE NULL END,
               tv.FixedParametersJson,
               CAST(ISNULL(o.IsInternal, 0) AS BIT)
        FROM agents.ToolVersions tv
        INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
        LEFT JOIN connectors.ConnectorOperations o ON o.ConnectorType = tv.ConnectorType
            AND EXISTS (SELECT 1 FROM connectors.ConnectorRegistry r WHERE r.ConnectorType = tv.ConnectorType AND r.TenantId IS NULL)
            AND o.OperationKey = COALESCE(tv.ConnectorOperationKey, CASE WHEN tv.ConnectorType = N'" + ConnectorOperationRule.HttpApiConnectorType + "' THEN N'" + ConnectorOperationRule.HttpApiDefaultOperationKey + "' END)" + @"
        LEFT JOIN connectors.ConnectorDefinitionVersions dv ON dv.DefinitionVersionId = tv.ConnectorDefinitionVersionId
        LEFT JOIN connectors.Connections dc ON dc.ConnectionId = tv.ConnectionId
        LEFT JOIN connectors.ConnectionRevisions dr ON dr.RevisionId = dc.ActiveRevisionId";

    private readonly string _connectionString;
    private readonly AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource _engines;
    private readonly AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator _validator;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    /// <param name="engines">Which engines and providers the platform has registered; null reads them from the connector catalog (<see cref="SqlRegisteredEngineSource"/>), the same source the wizard and the definition authoring use.</param>
    /// <param name="validator">The engine-aware manifest validator used to re-check a pinned definition version; null uses the shared HTTP validator plus the relational rules.</param>
    public SqlToolCatalogStore(
        string connectionString,
        AgentPlatform.AgentCatalog.Application.Connectors.IRegisteredEngineSource? engines = null,
        AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator? validator = null)
    {
        _connectionString = connectionString;
        _engines = engines ?? new SqlRegisteredEngineSource(connectionString);
        _validator = validator ?? new AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator(new AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await ReadVersionsByIdAsync(connection, null, tenantId, toolVersionIds, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Filter by the tenant and the optional project (plus tenant-wide tools).
    /// 2. Leave archived tools out unless <paramref name="includeArchived"/> is true (a constant SQL fragment, never a value).
    /// </remarks>
    public async Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var archivedFilter = includeArchived ? string.Empty : " AND t.ArchivedAt IS NULL";
        return await ReadSummariesAsync(
            connection,
            "WHERE t.TenantId = @T" + archivedFilter + " AND (@P IS NULL OR t.ProjectId = @P OR t.ProjectId IS NULL)",
            cancellationToken,
            ("@T", tenantId), ("@P", projectId)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Use the same tenant, archived and project WHERE clause as <see cref="ListAsync"/>.
    /// 2. Count the matching rows with that clause.
    /// 3. Read one page with ORDER BY name, id and OFFSET/FETCH.
    /// </remarks>
    public async Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var archivedFilter = includeArchived ? string.Empty : " AND t.ArchivedAt IS NULL";
        var where = "WHERE t.TenantId = @T" + archivedFilter + " AND (@P IS NULL OR t.ProjectId = @P OR t.ProjectId IS NULL)";
        await using var count = SqlCatalogSupport.Command(connection, null, "SELECT COUNT(*) FROM agents.Tools t " + where, ("@T", tenantId), ("@P", projectId));
        var total = (int)(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
        var size = Math.Clamp(pageSize, 1, 100);
        var offset = (int)Math.Min((long)(Math.Max(page, 1) - 1) * size, int.MaxValue);
        var items = await ReadSummariesCoreAsync(connection, where, (offset, size), cancellationToken, ("@T", tenantId), ("@P", projectId)).ConfigureAwait(false);
        return new CatalogPage<ToolSummary>(items, total);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Join the tool's versions to agents.AgentVersionTools and the agent versions to their agents.
    /// 2. Filter by the tool's tenant AND the agent's tenant, so another tenant's rows can never appear.
    /// </remarks>
    public async Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT a.AgentId, a.Name, a.ProjectId, av.AgentVersionId, av.VersionNumber, av.Status, tv.ToolVersionId, tv.VersionNumber
              FROM agents.ToolVersions tv
              INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
              INNER JOIN agents.AgentVersionTools avt ON avt.ToolVersionId = tv.ToolVersionId
              INNER JOIN agents.AgentVersions av ON av.AgentVersionId = avt.AgentVersionId
              INNER JOIN agents.Agents a ON a.AgentId = av.AgentId
              WHERE t.ToolId = @ToolId AND t.TenantId = @T AND a.TenantId = @T
              ORDER BY a.Name, av.VersionNumber, tv.VersionNumber;",
            ("@ToolId", toolId), ("@T", tenantId));
        var list = new List<AgentToolPinUsage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new AgentToolPinUsage(
                reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetGuid(3), reader.GetInt32(4), reader.GetString(5), reader.GetGuid(6), reader.GetInt32(7)));
        }

        return list;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Clear ArchivedAt for the tool in the caller's tenant only; nothing else on the row or its versions changes.
    /// 2. No matching row (missing or another tenant's) is not found; an already active tool matches and stays unchanged.
    /// </remarks>
    public async Task UnarchiveAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "UPDATE agents.Tools SET ArchivedAt = NULL WHERE ToolId = @ToolId AND TenantId = @T;",
            ("@ToolId", toolId), ("@T", tenantId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new AgentCatalogNotFoundException();
        }
    }

    /// <inheritdoc />
    public async Task<ToolDetail?> FindToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var summaries = await ReadSummariesAsync(
            connection, "WHERE t.TenantId = @T AND t.ToolId = @ToolId", cancellationToken, ("@T", tenantId), ("@ToolId", toolId)).ConfigureAwait(false);
        if (summaries.Count == 0)
        {
            return null;
        }

        await using var command = SqlCatalogSupport.Command(
            connection, null, VersionSelect + " WHERE t.TenantId = @T AND tv.ToolId = @ToolId ORDER BY tv.VersionNumber",
            ("@T", tenantId), ("@ToolId", toolId));
        var versions = await ReadVersionRowsAsync(command, cancellationToken).ConfigureAwait(false);
        return new ToolDetail(summaries[0], versions);
    }

    /// <inheritdoc />
    public async Task<Guid> InsertToolAsync(Guid tenantId, CreateToolRequest request, CancellationToken cancellationToken)
    {
        var toolId = Guid.NewGuid();
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "INSERT INTO agents.Tools (ToolId, TenantId, ProjectId, Name, Description) VALUES (@Id, @T, @P, @N, @D);",
            ("@Id", toolId), ("@T", tenantId), ("@P", request.ProjectId), ("@N", request.Name), ("@D", request.Description));
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627)
        {
            throw new AgentCatalogConflictException("A tool with this name already exists.");
        }

        return toolId;
    }

    /// <inheritdoc />
    public async Task ArchiveAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "UPDATE agents.Tools SET ArchivedAt = ISNULL(ArchivedAt, SYSUTCDATETIME()) WHERE ToolId = @ToolId AND TenantId = @T;",
            ("@ToolId", toolId), ("@T", tenantId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            throw new AgentCatalogNotFoundException();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 0. When the draft carries a definition pin, read the registered engines first, outside the transaction (no lock is held across that read).
    /// 1. Lock the tool row (UPDLOCK, HOLDLOCK), filtered by tenant: none means not found.
    /// 2. Refuse an archived tool.
    /// 3. Require the connector type to exist in connectors.ConnectorRegistry as a platform built-in (TenantId IS NULL, fail closed).
    /// 3b. Resolve the effective operation (the key, else the connector's default); a connector with no default needs a key, a key the
    ///     connector does not have is a validation error, and a Planned operation is refused with OPERATION_NOT_AVAILABLE.
    /// 4. If a Draft exists, update it in place and set AuthoredBy to the caller; otherwise insert the next version number.
    /// </remarks>
    public async Task<Guid> SaveDraftAsync(Guid tenantId, Guid toolId, Guid authorUserId, ToolDraft draft, CancellationToken cancellationToken)
    {
        // The registered engines are read BEFORE the transaction opens (a separate short read), so no lock is held while it runs.
        var registered = draft.Pin is null ? null : await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        return await SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT ArchivedAt FROM agents.Tools WITH (UPDLOCK, HOLDLOCK) WHERE ToolId = @ToolId AND TenantId = @T;",
                ("@ToolId", toolId), ("@T", tenantId)))
            await using (var reader = await lockCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
            {
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new AgentCatalogNotFoundException();
                }

                if (!reader.IsDBNull(0))
                {
                    throw new AgentCatalogConflictException("The tool is archived.");
                }
            }

            if (draft.Pin is { } pin)
            {
                draft = await ResolvePinAsync(connection, transaction, tenantId, toolId, draft, pin, registered!, cancellationToken).ConfigureAwait(false);
            }

            await using (var connectorCommand = SqlCatalogSupport.Command(
                connection, transaction,
                // Platform built-ins only (TenantId IS NULL, fail closed); a later tenant-custom connector will use TenantId IS NULL OR TenantId = the principal's tenant
                "SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = @C AND TenantId IS NULL;",
                ("@C", draft.ConnectorType)))
            {
                if (await connectorCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
                {
                    throw new AgentCatalogValidationException("ConnectorType is not registered in the connector registry.");
                }
            }

            bool connectorHasAvailableOperation;
            await using (var availabilityCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT CASE WHEN EXISTS (SELECT 1 FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.Status = N'Available') THEN 1 ELSE 0 END;",
                ("@C", draft.ConnectorType)))
            {
                connectorHasAvailableOperation = Convert.ToInt32(await availabilityCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
            }

            if (!connectorHasAvailableOperation)
            {
                throw new AgentCatalogValidationException(
                    ConnectorOperationRule.ConnectorNotAvailableCode,
                    $"Connector '{draft.ConnectorType}' has no available operation: no runtime has registered it on this platform, so tools on it cannot be saved yet.");
            }

            var effectiveKey = ConnectorOperationRule.EffectiveOperationKey(draft.ConnectorType, draft.ConnectorOperationKey);
            if (effectiveKey is null)
            {
                throw new AgentCatalogValidationException(
                    $"Connector '{draft.ConnectorType}' has no default operation, so ConnectorOperationKey is required. Choose one of its operations.");
            }

            {
                string? operationStatus = null;
                var operationIsInternal = false;
                await using (var operationCommand = SqlCatalogSupport.Command(
                    connection, transaction,
                    "SELECT o.Status, o.IsInternal FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.OperationKey = @K;",
                    ("@C", draft.ConnectorType), ("@K", effectiveKey)))
                await using (var operationReader = await operationCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (await operationReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        operationStatus = operationReader.GetString(0);
                        operationIsInternal = operationReader.GetBoolean(1);
                    }
                }

                if (operationStatus is null)
                {
                    throw new AgentCatalogValidationException($"ConnectorOperationKey '{effectiveKey}' is not an operation of connector '{draft.ConnectorType}'.");
                }

                // An internal engine entry (HttpApi 'definition') is reachable only through the definition pin, which forced the key above.
                if (operationIsInternal && draft.Pin is null)
                {
                    throw new AgentCatalogValidationException(
                        ConnectorOperationRule.NotAvailableCode,
                        $"The operation '{effectiveKey}' of connector '{draft.ConnectorType}' is an internal engine entry and cannot be chosen directly.");
                }

                if (ConnectorOperationRule.RefusalCode(operationStatus, true) is { } refusal)
                {
                    throw new AgentCatalogValidationException(
                        refusal,
                        $"The operation '{effectiveKey}' of connector '{draft.ConnectorType}' is not available (status {operationStatus}) and cannot be used yet: it has no runtime.");
                }
            }

            Guid? draftId;
            await using (var findDraft = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT ToolVersionId FROM agents.ToolVersions WHERE ToolId = @ToolId AND Status = 'Draft';",
                ("@ToolId", toolId)))
            {
                draftId = await findDraft.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
            }

            if (draftId is { } existing)
            {
                await using var update = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"UPDATE agents.ToolVersions
                      SET ConnectorType = @C, OperationConfigJson = @O, InputSchemaJson = @I, SideEffect = @S,
                          CredentialTargetType = @CT, CredentialScopeName = @CS, AuthoredBy = @U, ConnectorOperationKey = @K,
                          ConnectorDefinitionVersionId = @DV, ConnectionId = @CN, DefinitionOperationKey = @DK, MaxRecordsPerCall = @MR, FixedParametersJson = @FP
                      WHERE ToolVersionId = @V AND Status = 'Draft';",
                    ("@C", draft.ConnectorType), ("@O", draft.OperationConfigJson), ("@I", draft.InputSchemaJson),
                    ("@S", draft.SideEffect.ToString()), ("@CT", draft.CredentialTargetType), ("@CS", draft.CredentialScopeName),
                    ("@U", authorUserId), ("@V", existing), ("@K", draft.ConnectorOperationKey),
                    ("@DV", draft.Pin?.DefinitionVersionId), ("@CN", draft.Pin?.ConnectionId), ("@DK", draft.Pin?.OperationKey), ("@MR", draft.Pin?.MaxRecordsPerCall), ("@FP", draft.Pin?.FixedParametersJson));
                await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                return existing;
            }

            var newId = Guid.NewGuid();
            await using var insert = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO agents.ToolVersions
                    (ToolVersionId, ToolId, VersionNumber, Status, ConnectorType, OperationConfigJson, InputSchemaJson,
                     SideEffect, CredentialTargetType, CredentialScopeName, AuthoredBy, ConnectorOperationKey,
                     ConnectorDefinitionVersionId, ConnectionId, DefinitionOperationKey, MaxRecordsPerCall, FixedParametersJson)
                  SELECT @V, @ToolId, ISNULL(MAX(VersionNumber), 0) + 1, 'Draft', @C, @O, @I, @S, @CT, @CS, @U, @K, @DV, @CN, @DK, @MR, @FP
                  FROM agents.ToolVersions WHERE ToolId = @ToolId;",
                ("@V", newId), ("@ToolId", toolId), ("@C", draft.ConnectorType), ("@O", draft.OperationConfigJson),
                ("@I", draft.InputSchemaJson), ("@S", draft.SideEffect.ToString()), ("@CT", draft.CredentialTargetType),
                ("@CS", draft.CredentialScopeName), ("@U", authorUserId), ("@K", draft.ConnectorOperationKey),
                ("@DV", draft.Pin?.DefinitionVersionId), ("@CN", draft.Pin?.ConnectionId), ("@DK", draft.Pin?.OperationKey), ("@MR", draft.Pin?.MaxRecordsPerCall), ("@FP", draft.Pin?.FixedParametersJson));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return newId;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Find the version's tool in the caller's tenant (missing or foreign = not found) and lock the tool row.
    /// 2. Reload the version under the lock; a Published one is a conflict.
    /// 3. Compare the expected row version with the locked draft's; a mismatch is a conflict and nothing is changed.
    /// 4. Run the caller's validation over the locked content.
    /// 5. UPDATE to Published only while it is still a Draft, copying the tool's current name and description onto the
    ///    version in the same statement; the SQL triggers repeat immutability, the capture and maker-checker.
    /// </remarks>
    public Task PublishAsync(Guid tenantId, Guid toolVersionId, Guid publisherUserId, byte[] expectedRowVersion, Action<ToolVersionDefinition> validate, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            Guid toolId;
            await using (var find = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT t.ToolId FROM agents.ToolVersions tv INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
                  WHERE tv.ToolVersionId = @V AND t.TenantId = @T;",
                ("@V", toolVersionId), ("@T", tenantId)))
            {
                toolId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?
                    ?? throw new AgentCatalogNotFoundException();
            }

            await using (var lockCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT 1 FROM agents.Tools WITH (UPDLOCK, HOLDLOCK) WHERE ToolId = @ToolId;",
                ("@ToolId", toolId)))
            {
                await lockCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            }

            var version = (await ReadVersionsByIdAsync(connection, transaction, tenantId, new[] { toolVersionId }, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault() ?? throw new AgentCatalogNotFoundException();
            if (version.Status != DefinitionStatus.Draft)
            {
                throw new AgentCatalogConflictException("This version is already published.");
            }

            if (!SqlCatalogSupport.RowVersionMatches(version.RowVersion, expectedRowVersion))
            {
                throw new AgentCatalogConflictException(SqlCatalogSupport.StaleVersionMessage);
            }

            if (ConnectorOperationRule.IsBrowser(version.ConnectorType, version.ConnectorOperationKey))
            {
                // Deliverable 4: re-check the fixed Credential asset under the lock (deleted, retyped or repointed since the draft was saved).
                version = version with
                {
                    SecureTextAssetRefusalCode = await CheckSecureTextAssetAsync(
                        connection, transaction, tenantId, version.ProjectId, version.FixedParametersJson, version.CredentialTargetType, version.CredentialScopeName, cancellationToken).ConfigureAwait(false),
                };
            }

            validate(version);

            await using var publish = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE tv
                  SET Status = 'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(),
                      CapturedToolName = t.Name, CapturedToolDescription = t.Description
                  FROM agents.ToolVersions tv
                  INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
                  WHERE tv.ToolVersionId = @V AND tv.Status = 'Draft';",
                ("@U", publisherUserId), ("@V", toolVersionId));
            if (await publish.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new AgentCatalogConflictException("This version is already published.");
            }

            return true;
        }, cancellationToken);

    /// <summary>The one message for every unusable pin: a foreign, missing or mismatched definition version, connection or operation (C24).</summary>
    private const string PinInvalidMessage = "The definition version, connection or operation was not found, or does not match each other.";

    /// <summary>Resolves a definition pin inside the save transaction: tenant-filtered reads of the version, the connection and its active revision,
    /// then the forced content of a definition tool (C24, C25, C26, C30).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The save transaction (the tool row is locked).</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="toolId">The tool being saved.</param>
    /// <param name="draft">The submitted draft; its connector fields are overridden.</param>
    /// <param name="pin">The pin.</param>
    /// <param name="registered">The engines and providers the platform has registered (read before the transaction).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The draft with HttpApi, key definition, ReadOnly, an empty config, the connection's credential pair and the derived input schema. The connector shape is the SAME for
    /// every engine: a definition-backed tool is connector HttpApi with the internal operation key "definition" (the DB constraint CK_ToolVersions_DefinitionBinding and the Runner's
    /// DefinitionToolRuntime both key on the pin columns and dispatch by the pinned version's engine), so a Relational pin differs only in the derived schema.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the definition version in the caller's tenant; missing or foreign gives the one PIN message (same for a missing connection or operation).
    /// 2. Published is required for a new pin; Deprecated is kept only when the tool's current draft already pins exactly this; Draft and Archived are refused
    ///    (DEFINITION_VERSION_NOT_PUBLISHED).
    /// 3. Read the connection in the tenant: it must belong to the version's definition (else the PIN message), not be archived (CONNECTION_ARCHIVED) and have an Active
    ///    revision (CONNECTION_NOT_ACTIVE); copy the revision's credential pair.
    /// 4. Validate the version's manifest with the engine-aware validator and the registered engines (HttpApi goes to the shared HTTP validator exactly as before; Relational to the
    ///    relational parser). HTTP: find the operation key, validate the tool-fixed parameters against the declared parameters (S5) and derive the input schema from the remaining
    ///    declared parameters. Relational: find the operation (approvedQuery, readTable or describeSchema), refuse tool-fixed parameters (the engine binds only the model's arguments against
    ///    the published declaration) and derive the schema with RelationalToolSchemaDeriver. The tool cap may not exceed the connection's cap in either case.
    /// </remarks>
    private async Task<ToolDraft> ResolvePinAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid toolId, ToolDraft draft, DefinitionPin pin, AgentPlatform.AgentToolkit.Application.Manifests.RegisteredEngines registered, CancellationToken cancellationToken)
    {
        string versionStatus;
        string manifestJson;
        Guid definitionId;
        string engineType;
        await using (var versionCommand = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT v.Status, v.ManifestJson, v.DefinitionId, d.EngineType FROM connectors.ConnectorDefinitionVersions v INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = v.DefinitionId WHERE v.DefinitionVersionId = @V AND v.TenantId = @T;",
            ("@V", pin.DefinitionVersionId), ("@T", tenantId)))
        await using (var reader = await versionCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
            }

            versionStatus = reader.GetString(0);
            manifestJson = reader.GetString(1);
            definitionId = reader.GetGuid(2);
            engineType = reader.GetString(3);
        }

        if (versionStatus == "Deprecated")
        {
            await using var current = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT 1 FROM agents.ToolVersions WHERE ToolId = @ToolId AND Status = 'Draft' AND ConnectorDefinitionVersionId = @V AND ConnectionId = @C AND DefinitionOperationKey = @K;",
                ("@ToolId", toolId), ("@V", pin.DefinitionVersionId), ("@C", pin.ConnectionId), ("@K", pin.OperationKey));
            if (await current.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
            {
                throw new AgentCatalogValidationException("DEFINITION_VERSION_NOT_PUBLISHED", "A new tool pin needs a Published definition version; this one is deprecated.");
            }
        }
        else if (versionStatus != "Published")
        {
            throw new AgentCatalogValidationException("DEFINITION_VERSION_NOT_PUBLISHED", "A tool can only pin a Published definition version.");
        }

        Guid connectionDefinitionId;
        bool archived;
        Guid? activeRevisionId;
        await using (var connectionCommand = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT DefinitionId, CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END, ActiveRevisionId FROM connectors.Connections WHERE ConnectionId = @C AND TenantId = @T;",
            ("@C", pin.ConnectionId), ("@T", tenantId)))
        await using (var reader = await connectionCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
            }

            connectionDefinitionId = reader.GetGuid(0);
            archived = reader.GetInt32(1) == 1;
            activeRevisionId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
        }

        if (connectionDefinitionId != definitionId)
        {
            throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
        }

        if (archived)
        {
            throw new AgentCatalogValidationException("CONNECTION_ARCHIVED", "The connection is archived.");
        }

        if (activeRevisionId is null)
        {
            throw new AgentCatalogValidationException("CONNECTION_NOT_ACTIVE", "The connection has no active revision yet; a second person must activate one.");
        }

        string? targetType;
        string? scopeName;
        int connectionCap;
        await using (var revisionCommand = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT CredentialTargetType, CredentialScopeName, MaxRecordsPerCall FROM connectors.ConnectionRevisions WHERE RevisionId = @R AND TenantId = @T;",
            ("@R", activeRevisionId), ("@T", tenantId)))
        await using (var reader = await revisionCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new AgentCatalogValidationException("CONNECTION_NOT_ACTIVE", "The connection has no active revision yet; a second person must activate one.");
            }

            targetType = reader.IsDBNull(0) ? null : reader.GetString(0);
            scopeName = reader.IsDBNull(1) ? null : reader.GetString(1);
            connectionCap = reader.GetInt32(2);
        }

        if (AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator.IsRelationalManifest(manifestJson))
        {
            var relational = _validator.ParseRelational(manifestJson, registered)
                ?? throw new AgentCatalogValidationException("DEFINITION_INVALID", "The pinned definition version no longer validates.");
            var relationalOperation = relational.Operations.FirstOrDefault(o => string.Equals(o.Key, pin.OperationKey, StringComparison.Ordinal))
                ?? throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
            if (pin.MaxRecordsPerCall is { } relationalCap && (relationalCap < 1 || relationalCap > connectionCap))
            {
                throw new AgentCatalogValidationException("MAX_RECORDS_INVALID", "The tool record cap must be from 1 up to the connection's cap (at most 1,000).");
            }

            if (pin.FixedParametersJson is not null)
            {
                throw new AgentCatalogValidationException("FIXED_PARAMETERS_INVALID", "A tool over a Relational operation takes no fixed parameters; the operation's declaration is the contract.");
            }

            return draft with
            {
                ConnectorType = ConnectorOperationRule.HttpApiConnectorType,
                ConnectorOperationKey = ConnectorOperationRule.HttpApiDefinitionOperationKey,
                SideEffect = ToolSideEffect.ReadOnly,
                OperationConfigJson = "{}",
                CredentialTargetType = targetType,
                CredentialScopeName = scopeName,
                InputSchemaJson = AgentPlatform.AgentCatalog.Application.Connectors.RelationalToolSchemaDeriver.Derive(relationalOperation),
            };
        }

        if (string.Equals(engineType, AgentPlatform.AgentToolkit.Application.Manifests.BrowserDefinitionRules.EngineType, StringComparison.Ordinal))
        {
            return await ResolveBrowserPinAsync(connection, transaction, tenantId, toolId, draft, pin, targetType, scopeName, connectionCap, cancellationToken).ConfigureAwait(false);
        }

        var parsed = new AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator()
            .Validate(manifestJson, registered);
        if (!parsed.IsValid)
        {
            throw new AgentCatalogValidationException("DEFINITION_INVALID", "The pinned definition version no longer validates.");
        }

        var operation = parsed.Manifest!.Operations.FirstOrDefault(o => string.Equals(o.Key, pin.OperationKey, StringComparison.Ordinal))
            ?? throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
        if (pin.MaxRecordsPerCall is { } cap && (cap < 1 || cap > connectionCap))
        {
            throw new AgentCatalogValidationException("MAX_RECORDS_INVALID", "The tool record cap must be from 1 up to the connection's cap (at most 1,000).");
        }

        IReadOnlySet<string> fixedNames = new HashSet<string>(StringComparer.Ordinal);
        if (pin.FixedParametersJson is { } fixedJson)
        {
            var fixedProblem = AgentPlatform.AgentToolkit.Application.Definitions.DefinitionRequestBuilder.ValidateFixedParameters(operation, fixedJson, out fixedNames, parsed.Manifest!.Auth);
            if (fixedProblem is not null)
            {
                throw new AgentCatalogValidationException("FIXED_PARAMETERS_INVALID", fixedProblem);
            }
        }

        return draft with
        {
            ConnectorType = ConnectorOperationRule.HttpApiConnectorType,
            ConnectorOperationKey = ConnectorOperationRule.HttpApiDefinitionOperationKey,
            SideEffect = ToolSideEffect.ReadOnly,
            OperationConfigJson = "{}",
            CredentialTargetType = targetType,
            CredentialScopeName = scopeName,
            InputSchemaJson = AgentPlatform.AgentToolkit.Application.Manifests.DefinitionToolSchemaDeriver.Derive(operation, fixedNames),
        };
    }

    /// <summary>Resolves the pin of a BROWSER tool (build-browser-engine; BE-C01, BE-C18, BE-C28, BE-C29): the same tenant-filtered reads as a definition tool, then the forced content of a browser tool.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The save transaction.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="toolId">The tool being saved (its project scopes the Credential asset lookup).</param>
    /// <param name="draft">The submitted draft; its connector fields are overridden.</param>
    /// <param name="pin">The pin (the operation key is the browser operation).</param>
    /// <param name="targetType">The active revision's credential target type.</param>
    /// <param name="scopeName">The active revision's credential scope.</param>
    /// <param name="connectionCap">The connection's record cap.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The draft with BrowserAutomation, the operation key, the operation's own side effect, an empty config, the connection's credential pair and the derived input schema.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The operation key must be one of the 24 browser operations that have a runtime; anything else is the one PIN message.
    /// 2. Read the operation's catalog row (side effect, input schema); a missing row is the PIN message (an unavailable one is refused by the caller's availability checks).
    /// 3. Validate the fixed parameters against the schema and the connection's pinned scope (BrowserToolRules), then derive the closed schema for the model.
    /// 4. A fixed secure reference names a Credential asset: it must exist in the tool's project or the shared assets, be a Credential asset and point at the connection's credential pair.
    /// </remarks>
    private static async Task<ToolDraft> ResolveBrowserPinAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid toolId, ToolDraft draft, DefinitionPin pin, string? targetType, string? scopeName, int connectionCap, CancellationToken cancellationToken)
    {
        if (!ConnectorOperationRule.IsBrowser(ConnectorOperationRule.BrowserConnectorType, pin.OperationKey))
        {
            throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
        }

        string sideEffect;
        string inputSchema;
        await using (var operationCommand = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT o.SideEffect, o.InputSchema FROM connectors.ConnectorOperations o INNER JOIN connectors.ConnectorRegistry r ON r.ConnectorType = o.ConnectorType AND r.TenantId IS NULL WHERE o.ConnectorType = @C AND o.OperationKey = @K;",
            ("@C", ConnectorOperationRule.BrowserConnectorType), ("@K", pin.OperationKey)))
        await using (var reader = await operationCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", PinInvalidMessage);
            }

            sideEffect = reader.GetString(0);
            inputSchema = reader.GetString(1);
        }

        if (pin.MaxRecordsPerCall is { } cap && (cap < 1 || cap > connectionCap))
        {
            throw new AgentCatalogValidationException("MAX_RECORDS_INVALID", "The tool record cap must be from 1 up to the connection's cap (at most 1,000).");
        }

        IReadOnlySet<string> fixedNames = new HashSet<string>(StringComparer.Ordinal);
        if (pin.FixedParametersJson is { } fixedJson)
        {
            var checkedFixed = BrowserToolRules.ValidateFixed(pin.OperationKey, fixedJson, scopeName, inputSchema);
            if (!checkedFixed.IsValid)
            {
                throw new AgentCatalogValidationException(checkedFixed.Code!, checkedFixed.Message!);
            }

            fixedNames = checkedFixed.FixedNames;
            if (fixedNames.Contains(BrowserToolRules.SecureTextRefName))
            {
                Guid? toolProjectId;
                await using (var projectCommand = SqlCatalogSupport.Command(
                    connection, transaction, "SELECT ProjectId FROM agents.Tools WHERE ToolId = @ToolId AND TenantId = @T;", ("@ToolId", toolId), ("@T", tenantId)))
                {
                    var value = await projectCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                    toolProjectId = value is Guid id ? id : null;
                }

                if (await CheckSecureTextAssetAsync(connection, transaction, tenantId, toolProjectId, fixedJson, targetType, scopeName, cancellationToken).ConfigureAwait(false) is { } assetRefusal)
                {
                    throw new AgentCatalogValidationException(assetRefusal, assetRefusal == BrowserToolRules.ScopeMismatchCode ? BrowserToolRules.ScopeMismatchMessage : BrowserToolRules.AssetNotFoundMessage);
                }
            }
        }

        return draft with
        {
            ConnectorType = ConnectorOperationRule.BrowserConnectorType,
            ConnectorOperationKey = pin.OperationKey,
            SideEffect = string.Equals(sideEffect, "Write", StringComparison.Ordinal) ? ToolSideEffect.Write : ToolSideEffect.ReadOnly,
            OperationConfigJson = "{}",
            CredentialTargetType = targetType,
            CredentialScopeName = scopeName,
            InputSchemaJson = BrowserToolRules.DeriveSchema(inputSchema, fixedNames),
        };
    }

    /// <summary>Checks a browser tool's fixed Credential asset (build-destination-simplification deliverable 4) against assets.Assets.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The current transaction, or null.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="toolProjectId">The tool's project, or null for a tenant-wide tool (then only shared assets are reachable).</param>
    /// <param name="fixedParametersJson">The fixed values text.</param>
    /// <param name="pinnedTargetType">The connection's Active revision target type.</param>
    /// <param name="pinnedScopeName">The connection's Active revision scope name.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Null when there is no asset reference or the asset is usable; else SECURE_TEXT_ASSET_NOT_FOUND or SECURE_TEXT_SCOPE_MISMATCH.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No well-formed asset reference: null (the shape is the rules' business).
    /// 2. One parameterized read of the asset by name in the tenant, from the tool's project or the shared assets; the project row wins (the same precedence as {{assets.Name}} and
    ///    as the Runner's resolution for the run's project). An asset of any other project is never read, so it is the same answer as a missing one.
    /// 3. Decide with BrowserToolRules.DecideAsset (Credential type; pair equals the pinned pair).
    /// </remarks>
    internal static async Task<string?> CheckSecureTextAssetAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid? toolProjectId, string? fixedParametersJson, string? pinnedTargetType, string? pinnedScopeName, CancellationToken cancellationToken)
    {
        if (!BrowserToolRules.TryGetCredentialAssetName(fixedParametersJson, out var assetName))
        {
            return null;
        }

        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT TOP (1) a.AssetTypeId, a.CredentialTargetType, a.CredentialScopeName FROM assets.Assets a
              WHERE a.TenantId = @T AND a.Name = @N AND (a.ProjectId IS NULL OR a.ProjectId = @P)
              ORDER BY CASE WHEN a.ProjectId IS NULL THEN 1 ELSE 0 END;",
            ("@T", tenantId), ("@N", assetName), ("@P", (object?)toolProjectId ?? DBNull.Value));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return BrowserToolRules.DecideAsset(false, false, null, null, pinnedTargetType, pinnedScopeName);
        }

        const byte credentialType = 5; // ref.AssetTypeCodes: Credential
        return BrowserToolRules.DecideAsset(
            true, reader.GetByte(0) == credentialType, reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), pinnedTargetType, pinnedScopeName);
    }

    /// <summary>Reads tool versions by id, tenant-filtered, on an existing connection (and transaction, when given).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The current transaction, or null.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="ids">The tool version ids.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The versions found in the tenant.</returns>
    internal static async Task<IReadOnlyList<ToolVersionDefinition>> ReadVersionsByIdAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return Array.Empty<ToolVersionDefinition>();
        }

        var (names, parameters) = SqlCatalogSupport.InList("v", ids);
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            VersionSelect + $" WHERE t.TenantId = @T AND tv.ToolVersionId IN ({names}) ORDER BY t.Name, tv.VersionNumber",
            parameters.Append(("@T", (object?)tenantId)).ToArray());
        return await ReadVersionRowsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Executes a tool-version query built from <c>VersionSelect</c> and maps every row.</summary>
    private static async Task<IReadOnlyList<ToolVersionDefinition>> ReadVersionRowsAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        var list = new List<ToolVersionDefinition>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ToolVersionDefinition(
                reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2),
                reader.GetString(3), reader.GetString(4), reader.GetInt32(5),
                Enum.Parse<DefinitionStatus>(reader.GetString(6)),
                reader.GetString(7), reader.GetString(8), reader.GetString(9),
                Enum.Parse<ToolSideEffect>(reader.GetString(10)),
                reader.IsDBNull(11) ? null : reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.GetGuid(13), reader.IsDBNull(14) ? null : reader.GetGuid(14),
                reader.GetDateTime(15), reader.IsDBNull(16) ? null : reader.GetDateTime(16),
                RowVersionToken.Format((byte[])reader.GetValue(17)),
                reader.GetInt32(18) == 1,
                reader.IsDBNull(19) ? null : reader.GetString(19),
                reader.IsDBNull(20) ? null : reader.GetString(20),
                reader.GetInt32(21) == 1,
                reader.IsDBNull(22) ? null : reader.GetGuid(22), reader.IsDBNull(23) ? null : reader.GetGuid(23),
                reader.IsDBNull(24) ? null : reader.GetString(24), reader.IsDBNull(25) ? null : reader.GetInt32(25),
                reader.IsDBNull(26) ? null : reader.GetString(26),
                reader.IsDBNull(27) ? null : reader.GetString(27),
                reader.GetBoolean(28)));
        }

        return list;
    }

    /// <summary>Reads tool summaries (latest, draft and latest-published version info) matching a constant WHERE fragment.</summary>
    private static Task<IReadOnlyList<ToolSummary>> ReadSummariesAsync(
        SqlConnection connection, string whereClause, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        ReadSummariesCoreAsync(connection, whereClause, null, cancellationToken, parameters);

    /// <summary>Reads tool summaries; with <paramref name="page"/> given, only that OFFSET/FETCH window of the ordered rows.</summary>
    private static async Task<IReadOnlyList<ToolSummary>> ReadSummariesCoreAsync(
        SqlConnection connection, string whereClause, (int Offset, int Size)? page, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var paging = page is { } p ? $" OFFSET {p.Offset} ROWS FETCH NEXT {p.Size} ROWS ONLY" : string.Empty;
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT t.ToolId, t.ProjectId, t.Name, t.Description, t.CreatedAt,
                     (SELECT MAX(v.VersionNumber) FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId),
                     (SELECT TOP 1 v.ToolVersionId FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId AND v.Status = 'Draft'),
                     (SELECT TOP 1 v.ToolVersionId FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId AND v.Status = 'Published' ORDER BY v.VersionNumber DESC),
                     (SELECT MAX(v.VersionNumber) FROM agents.ToolVersions v WHERE v.ToolId = t.ToolId AND v.Status = 'Published'),
                     p.Name, t.ArchivedAt
              FROM agents.Tools t
              LEFT JOIN projects.Projects p ON p.ProjectId = t.ProjectId AND p.TenantId = t.TenantId " + whereClause + " ORDER BY t.Name, t.ToolId" + paging,
            parameters);
        var list = new List<ToolSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ToolSummary(
                reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetDateTime(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetGuid(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7), reader.IsDBNull(8) ? null : reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetDateTime(10)));
        }

        return list;
    }
}
