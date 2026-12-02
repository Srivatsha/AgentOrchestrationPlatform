// File: SqlApprovalSettingsStore.cs
// SQL Server persistence for the tenant setting "Require a second person" (tenancy.TenantApprovalSettings, migration 0085). One row per tenant keyed by TenantId; migration 0085 seeds every
// tenant with "on". Every statement is keyed by the tenant passed in (taken from the validated caller or the run, never from a request body). All SQL is parameterized.

using AgentPlatform.AgentCatalog.Application.Services;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Tenant approval setting persistence over SQL Server.</summary>
public sealed class SqlApprovalSettingsStore : IApprovalSettingsStore
{
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The catalog database connection string.</param>
    public SqlApprovalSettingsStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>Steps: SELECT the tenant's row only; no row is null (the policy reads that as "required").</remarks>
    public async Task<TenantApprovalSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            "SELECT RequireSecondPerson, UpdatedAt, UpdatedByUserId FROM tenancy.TenantApprovalSettings WHERE TenantId = @T;",
            ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new TenantApprovalSettings(reader.GetBoolean(0), reader.GetDateTime(1), reader.IsDBNull(2) ? null : reader.GetGuid(2));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. UPDATE the tenant's row with the row locked; when none was updated, INSERT it. Both run in one transaction, so two concurrent saves cannot both insert (the primary key is the backstop).
    /// </remarks>
    public Task UpsertAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId, CancellationToken cancellationToken) =>
        SqlCatalogSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using var update = SqlCatalogSupport.Command(
                connection, transaction,
                @"UPDATE tenancy.TenantApprovalSettings WITH (UPDLOCK, HOLDLOCK)
                  SET RequireSecondPerson = @V, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @U
                  WHERE TenantId = @T;",
                ("@V", requireSecondPerson), ("@U", actorUserId), ("@T", tenantId));
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            {
                await using var insert = SqlCatalogSupport.Command(
                    connection, transaction,
                    "INSERT INTO tenancy.TenantApprovalSettings (TenantId, RequireSecondPerson, UpdatedByUserId) VALUES (@T, @V, @U);",
                    ("@T", tenantId), ("@V", requireSecondPerson), ("@U", actorUserId));
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken);
}
