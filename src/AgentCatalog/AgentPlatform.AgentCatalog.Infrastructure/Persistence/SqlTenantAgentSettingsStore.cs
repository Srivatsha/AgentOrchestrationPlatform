// File: SqlTenantAgentSettingsStore.cs
// SQL Server persistence for a tenant's tool-call maximum (agents.TenantAgentSettings, migration 0038).
// One optional row per tenant, keyed by TenantId; every statement filters or keys by the tenant passed in
// (taken from the validated caller or the run, never from a request body). No row means the platform defaults,
// which the service applies. ToolResultWindow (migration 0064) is the optional tenant default for tool-result windowing. MaxDelegationDepth (migration 0086) is the delegation depth limit (1 to 3, default 3); UpsertAsync never touches it and
// UpsertDelegationDepthAsync touches nothing else. All SQL is parameterized.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Tenant tool-call maximum persistence over SQL Server.</summary>
public sealed class SqlTenantAgentSettingsStore : ITenantAgentSettingsStore
{
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    public SqlTenantAgentSettingsStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    public async Task<TenantAgentSettingsRow?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "SELECT MaxToolCallsPerResponse, MaxToolCallsPerNode, UpdatedAt, UpdatedByUserId, ToolResultWindow, MaxDelegationDepth FROM agents.TenantAgentSettings WHERE TenantId = @T;",
            ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new TenantAgentSettingsRow(
            new AgentToolCallLimits(reader.GetInt32(0), reader.GetInt32(1)),
            reader.GetDateTime(2),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.IsDBNull(4) ? null : reader.GetInt32(4),
            reader.GetInt32(5));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. UPDATE only MaxDelegationDepth (and who and when) on the tenant's row, locked; the tool-call maximums are not touched.
    /// 2. When no row was updated, INSERT one holding the given defaults for the maximums and the depth (the CHECK refuses a depth outside 1 to 3 as a backstop).
    /// </remarks>
    public Task UpsertDelegationDepthAsync(Guid tenantId, int maxDelegationDepth, AgentToolCallLimits defaultsForNewRow, Guid actorUserId, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE agents.TenantAgentSettings WITH (UPDLOCK, HOLDLOCK)
                  SET MaxDelegationDepth = @D, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @U
                  WHERE TenantId = @T;",
                ("@D", maxDelegationDepth), ("@U", actorUserId), ("@T", tenantId));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                await using var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode, MaxDelegationDepth, UpdatedByUserId)
                      VALUES (@T, @R, @N, @D, @U);",
                    ("@T", tenantId), ("@R", defaultsForNewRow.MaxToolCallsPerResponse), ("@N", defaultsForNewRow.MaxToolCallsPerNode), ("@D", maxDelegationDepth), ("@U", actorUserId));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. UPDATE the tenant's row; when none was updated, INSERT it. Both run in one transaction with the row locked, so two
    ///    concurrent saves cannot both insert (the primary key is the backstop and a lost race is retried by the helper).
    /// </remarks>
    public Task UpsertAsync(Guid tenantId, AgentToolCallLimits limits, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE agents.TenantAgentSettings WITH (UPDLOCK, HOLDLOCK)
                  SET MaxToolCallsPerResponse = @R, MaxToolCallsPerNode = @N, ToolResultWindow = @W, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @U
                  WHERE TenantId = @T;",
                ("@R", limits.MaxToolCallsPerResponse), ("@N", limits.MaxToolCallsPerNode), ("@W", toolResultWindow), ("@U", actorUserId), ("@T", tenantId));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                await using var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"INSERT INTO agents.TenantAgentSettings (TenantId, MaxToolCallsPerResponse, MaxToolCallsPerNode, ToolResultWindow, UpdatedByUserId)
                      VALUES (@T, @R, @N, @W, @U);",
                    ("@T", tenantId), ("@R", limits.MaxToolCallsPerResponse), ("@N", limits.MaxToolCallsPerNode), ("@W", toolResultWindow), ("@U", actorUserId));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
}
