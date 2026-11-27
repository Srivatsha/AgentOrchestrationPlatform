// File: SqlCredentialPresenceChecks.cs
// The Platform API's side of the "is this login in the vault?" queue (build-project-connections R3-B3; migration 0071; security amendment SE-R02): it INSERTS Pending rows into
// security.CredentialPresenceChecks and READS the latest row of a pair. It never asks the vault: the Credential Broker's worker claims the rows and answers them. The Platform API's database
// principal has app_role plus platform_api_restrictions (DENY UPDATE, DELETE on this table), so it cannot change or delete a check. Every statement is parameterised and filtered by the caller's
// tenant id (from the validated token). One Pending row per (tenant, pair): the filtered unique index makes a second insert fail (2601 or 2627), and the existing Pending row's id is returned instead.
// The table never holds a username, password, vault path, entry name or vault text.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Queues and reads vault presence checks.</summary>
public sealed class SqlCredentialPresenceChecks : ICredentialPresenceChecks
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialPresenceChecks(Func<string> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. INSERT a Pending row for the caller's tenant and pair (RequestedBy the caller) and read its id.
    /// 2. A unique-index violation (2601 or 2627) means a Pending check already exists for the pair: read and return its id (created = false). If it was closed in the meantime, try the insert once more.
    /// </remarks>
    public async Task<(Guid CheckId, bool Created)> QueueAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                await using var insert = Command(
                    connection,
                    "INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) OUTPUT inserted.CheckId VALUES (@Tenant, @Target, @Scope, @User);",
                    tenantId, targetType, scopeName);
                insert.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
                return ((Guid)(await insert.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!, true);
            }
            catch (SqlException ex) when (ex.Number is 2601 or 2627)
            {
                await using var existing = Command(
                    connection,
                    "SELECT TOP 1 CheckId FROM security.CredentialPresenceChecks WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope AND [Status] = N'Pending' ORDER BY RequestedAt;",
                    tenantId, targetType, scopeName);
                if (await existing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id)
                {
                    return (id, false);
                }
            }
        }

        throw new InvalidOperationException("The vault check could not be queued.");
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered SELECT of the newest row of the pair; none is notChecked.</remarks>
    public async Task<VaultCheckState> LatestAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "SELECT TOP 1 CheckId, [Status], Result, CheckedAt FROM security.CredentialPresenceChecks WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope ORDER BY RequestedAt DESC;",
            tenantId, targetType, scopeName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new VaultCheckState("notChecked", null, null, null);
        }

        return new VaultCheckState(
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
            reader.GetGuid(0));
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant- and target-filtered SELECT that numbers each scope's rows newest first (ROW_NUMBER over the scope) and keeps the first; the result is keyed by scope name, case-insensitive. No per-login query.</remarks>
    public async Task<IReadOnlyDictionary<string, VaultCheckState>> LatestForTargetAsync(Guid tenantId, string targetType, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT ScopeName, CheckId, [Status], Result, CheckedAt FROM (SELECT ScopeName, CheckId, [Status], Result, CheckedAt, " +
            "ROW_NUMBER() OVER (PARTITION BY ScopeName ORDER BY RequestedAt DESC) AS Rn FROM security.CredentialPresenceChecks WHERE TenantId = @Tenant AND TargetType = @Target) latest WHERE Rn = 1;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Target", SqlDbType.NVarChar, 50) { Value = targetType });
        var result = new Dictionary<string, VaultCheckState>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result[reader.GetString(0)] = new VaultCheckState(
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc),
                reader.GetGuid(1));
        }

        return result;
    }

    /// <summary>Builds a parameterised command with the tenant, target type and scope parameters.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="sql">The constant statement.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <returns>The command.</returns>
    private static SqlCommand Command(SqlConnection connection, string sql, Guid tenantId, string targetType, string scopeName)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Target", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@Scope", SqlDbType.NVarChar, 40) { Value = scopeName });
        return command;
    }
}
