// File: SqlCredentialLoginScopes.cs
// The SQL implementation of ICredentialLoginScopes over security.TenantCredentialScopes (migration 0065) and registry.AllowedCredentialScopes (build-browser-connection-wizard A3/A4).
// Every statement is parameterised and filtered by the caller's tenant id (from the validated token). The table never holds a username, password, vault path or secret name.
// app_role may read and insert, update only LoginWrittenBy and LoginWrittenAt, and never delete (migration 0065), so a registered scope cannot be unregistered or re-keyed here.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads and writes the tenant's registered credential scopes.</summary>
public sealed class SqlCredentialLoginScopes : ICredentialLoginScopes
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialLoginScopes(Func<string> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one statement answers 2 (Taken) when the pair is on the platform list or the tenant's row has a login written, 1 (ReservedUnwritten) when the tenant's row exists with no login yet, else 0 (Free).</remarks>
    public async Task<LoginScopeState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            @"SELECT CASE
                   WHEN EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @Target AND ScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope AND LoginWrittenAt IS NOT NULL) THEN 2
                   WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope) THEN 1
                   ELSE 0 END;",
            tenantId, targetType, scopeName);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) switch
        {
            2 => LoginScopeState.Taken,
            1 => LoginScopeState.ReservedUnwritten,
            _ => LoginScopeState.Free,
        };
    }

    /// <inheritdoc/>
    /// <remarks>Steps: INSERT the row (CreatedBy the caller); a primary-key violation (2627 or 2601) means a concurrent add took it and answers false.</remarks>
    public async Task<bool> TryReserveAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@Tenant, @Target, @Scope, @User);",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: UPDATE only LoginWrittenBy and LoginWrittenAt of the tenant's row; no row updated is a failure (the scope must have been reserved).</remarks>
    public async Task MarkLoginWrittenAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "UPDATE security.TenantCredentialScopes SET LoginWrittenBy = @User, LoginWrittenAt = SYSUTCDATETIME() WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope;",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("The registered scope row was not found.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one existence check on the CALLER'S tenant row only (a platform-list scope has no tenant row, another tenant's row has another key).</remarks>
    public async Task<bool> IsTenantRegisteredAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "SELECT CASE WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope) THEN 1 ELSE 0 END;",
            tenantId, targetType, scopeName);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }

    /// <summary>Opens a connection to the platform database.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The open connection.</returns>
    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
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
