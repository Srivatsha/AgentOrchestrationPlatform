// File: SqlCredentialLoginScopes.cs
// The SQL implementation of ICredentialLoginScopes over security.TenantCredentialScopes (migration 0065) and registry.AllowedCredentialScopes (build-browser-connection-wizard A3/A4).
// Every statement is parameterised and filtered by the caller's tenant id (from the validated token). The table never holds a username, password, vault path or secret name.
// app_role may read and insert, update only LoginWrittenBy, LoginWrittenAt, LoginReplacedBy and LoginReplacedAt, and never delete (migrations 0065 and 0067), so a registered scope cannot be unregistered or re-keyed here.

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
    /// <remarks>
    /// Steps: one statement answers 2 (Taken) when the pair is on the platform list, or when the tenant has for it ANY connection revision (any status), Credential asset, project link revision, workflow
    /// credential declaration or registry row with a login written (SE-P03: an add must never overwrite a vault entry something else reads); 1 (ReservedUnwritten) only for a registry row with no login
    /// ever written that THIS caller created for THIS project (null-safe); 2 for any other registry row; else 0 (Free).
    /// </remarks>
    public async Task<LoginScopeState> GetStateAsync(Guid tenantId, string targetType, string scopeName, Guid userId, Guid? projectId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            @"SELECT CASE
                   WHEN EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @Target AND ScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM connectors.ConnectionRevisions WHERE TenantId = @Tenant AND CredentialTargetType = @Target AND CredentialScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM assets.Assets WHERE TenantId = @Tenant AND AssetTypeId = 5 AND CredentialTargetType = @Target AND CredentialScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM connectors.ProjectConnectionLinkRevisions WHERE TenantId = @Tenant AND CredentialTargetType = @Target AND CredentialScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM registry.CredentialScopeDeclarations d
                                INNER JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = d.WorkflowVersionId
                                INNER JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId
                                WHERE w.TenantId = @Tenant AND d.TargetType = @Target AND d.ScopeName = @Scope) THEN 2
                   WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope AND (LoginWrittenAt IS NOT NULL OR CreatedAsLoginAt IS NOT NULL)) THEN 2
                   WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope
                                AND CreatedBy = @User AND ((ProjectId IS NULL AND @Project IS NULL) OR ProjectId = @Project)) THEN 1
                   WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope) THEN 2
                   ELSE 0 END;",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        command.Parameters.Add(new SqlParameter("@Project", SqlDbType.UniqueIdentifier) { Value = (object?)projectId ?? DBNull.Value });
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) switch
        {
            2 => LoginScopeState.Taken,
            1 => LoginScopeState.ReservedUnwritten,
            _ => LoginScopeState.Free,
        };
    }

    /// <inheritdoc/>
    /// <remarks>Steps: INSERT the row (CreatedBy the caller, ProjectId the project the login is added for; set once, never updated) with CreatedAsLoginAt now (SE-R07: the pair is Taken from this moment, even if the asset is later deleted, so a vault entry name is never silently reused); a primary-key violation (2627 or 2601) means a concurrent add took it and answers false.</remarks>
    public async Task<bool> TryReserveAsync(Guid tenantId, Guid userId, string targetType, string scopeName, Guid? projectId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId, CreatedAsLoginAt) VALUES (@Tenant, @Target, @Scope, @User, @Project, SYSUTCDATETIME());",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        command.Parameters.Add(new SqlParameter("@Project", SqlDbType.UniqueIdentifier) { Value = (object?)projectId ?? DBNull.Value });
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
    /// <remarks>Steps: UPDATE CreatedAsLoginAt to now on the tenant's row for the pair that THIS user created and that is not yet marked; no row updated is not an error (an already-marked or foreign row stays as it is).</remarks>
    public async Task MarkCreatedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            "UPDATE security.TenantCredentialScopes SET CreatedAsLoginAt = SYSUTCDATETIME() WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope AND CreatedBy = @User AND CreatedAsLoginAt IS NULL;",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
    /// <remarks>Steps: UPDATE LoginWrittenBy and LoginWrittenAt as for any write, plus LoginReplacedBy and LoginReplacedAt (migration 0067); no row updated is a failure.</remarks>
    public async Task MarkLoginReplacedAsync(Guid tenantId, Guid userId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            @"UPDATE security.TenantCredentialScopes
                 SET LoginWrittenBy = @User, LoginWrittenAt = SYSUTCDATETIME(), LoginReplacedBy = @User, LoginReplacedAt = SYSUTCDATETIME()
               WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope;",
            tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@User", SqlDbType.UniqueIdentifier) { Value = userId });
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("The registered scope row was not found.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a DEDICATED connection and ask sp_getapplock for an exclusive, Session-owned lock named after the tenant, target type and scope, with a zero timeout (nobody waits).
    /// 2. Not granted (code below 0): close the connection and answer null.
    /// 3. Granted: the returned handle releases the lock with sp_releaseapplock and closes the connection on dispose; a dropped connection also frees a session lock, so no path leaves it held.
    /// </remarks>
    public async Task<IAsyncDisposable?> TryLockAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var resource = "credlogin:" + tenantId.ToString("N") + ":" + targetType + ":" + scopeName.ToLowerInvariant();
            await using var command = connection.CreateCommand();
            command.CommandText = "sp_getapplock";
            command.CommandType = CommandType.StoredProcedure;
            command.Parameters.Add(new SqlParameter("@Resource", SqlDbType.NVarChar, 255) { Value = resource });
            command.Parameters.Add(new SqlParameter("@LockMode", SqlDbType.NVarChar, 32) { Value = "Exclusive" });
            command.Parameters.Add(new SqlParameter("@LockOwner", SqlDbType.NVarChar, 32) { Value = "Session" });
            command.Parameters.Add(new SqlParameter("@LockTimeout", SqlDbType.Int) { Value = 0 });
            var result = new SqlParameter("@Result", SqlDbType.Int) { Direction = ParameterDirection.ReturnValue };
            command.Parameters.Add(result);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            if (Convert.ToInt32(result.Value) < 0)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return new AppLock(connection, resource);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one existence check on the CALLER'S tenant row only (a platform-list scope has no tenant row, another tenant's row has another key) that is NOT also on the platform list (SE-L02: a pair on both is operator curated, so a tenant row must never open it to replacement).</remarks>
    public async Task<bool> IsTenantRegisteredAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            @"SELECT CASE WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @Tenant AND TargetType = @Target AND ScopeName = @Scope)
                  AND NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @Target AND ScopeName = @Scope) THEN 1 ELSE 0 END;",
            tenantId, targetType, scopeName);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered SELECT of the caller's registry row's ProjectId; a pair that is also on the platform list is never "registered" here (operator curated, SE-L02).</remarks>
    public async Task<LoginScopeRegistration> FindRegistrationAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = Command(
            connection,
            @"SELECT s.ProjectId, CASE WHEN EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @Target AND ScopeName = @Scope) THEN 1 ELSE 0 END
              FROM security.TenantCredentialScopes s WHERE s.TenantId = @Tenant AND s.TargetType = @Target AND s.ScopeName = @Scope;",
            tenantId, targetType, scopeName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new LoginScopeRegistration(false, null);
        }

        return new LoginScopeRegistration(reader.GetInt32(1) == 0, reader.IsDBNull(0) ? null : reader.GetGuid(0));
    }

    /// <summary>Builds the handle that holds a Session applock until it is disposed.</summary>
    private sealed class AppLock : IAsyncDisposable
    {
        private readonly SqlConnection _connection;
        private readonly string _resource;

        /// <summary>Wraps the connection that owns the lock.</summary>
        /// <param name="connection">The dedicated open connection.</param>
        /// <param name="resource">The lock resource name.</param>
        public AppLock(SqlConnection connection, string resource)
        {
            _connection = connection;
            _resource = resource;
        }

        /// <summary>Releases the lock (best effort: the session ending frees it anyway) and closes the connection.</summary>
        /// <returns>A task.</returns>
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = _connection.CreateCommand();
                command.CommandText = "sp_releaseapplock";
                command.CommandType = CommandType.StoredProcedure;
                command.Parameters.Add(new SqlParameter("@Resource", SqlDbType.NVarChar, 255) { Value = _resource });
                command.Parameters.Add(new SqlParameter("@LockOwner", SqlDbType.NVarChar, 32) { Value = "Session" });
                await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (SqlException)
            {
                // The session lock is freed when the connection closes below.
            }
            finally
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
        }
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
