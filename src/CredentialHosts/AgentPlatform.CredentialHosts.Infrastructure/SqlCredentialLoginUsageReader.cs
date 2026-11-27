// File: SqlCredentialLoginUsageReader.cs
// The SQL implementation of ICredentialLoginUsageReader (build-project-connections A6; brief D9 SE-P01): where a credential PAIR is used, for the Credential asset view's "Signs in to these
// connections" list. It reads BY PAIR, never by asset id, so a pair shared by several assets, a connection's own login and a project link all show: every connection with an Active
// (Approved) or Draft (WaitingForApproval) revision on the pair, and every live project link with an Approved or Pending revision that froze it. It also reads when and by whom the vault value
// was last written (security.TenantCredentialScopes, a display name through the SAME tenant's membership, never an e-mail). One parameterised, tenant-filtered statement per list. It never touches
// the vault and returns no value, username, vault path or secret name.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads where a credential pair is used.</summary>
public sealed class SqlCredentialLoginUsageReader : ICredentialLoginUsageReader
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialLoginUsageReader(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the marker of the tenant's registry row: when the login pointer was created (CreatedAsLoginAt; revision 3) or, for a row written before revision 3, when its login was last written (LoginWrittenAt), and that person's display name ("Unknown user" when no longer a member).
    /// 2. Read the connections whose Active or Draft revision names the pair (via "connection").
    /// 3. Read the live links whose Approved or Pending revision froze the pair (via "link") with the project name (null outside a project).
    /// </remarks>
    public async Task<LoginUsage> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        DateTime? at = null;
        string? by = null;
        await using (var command = Command(
            connection,
            @"SELECT COALESCE(s.LoginWrittenAt, s.CreatedAsLoginAt), u.DisplayName
              FROM security.TenantCredentialScopes s
              LEFT JOIN tenancy.TenantUsers tu ON tu.TenantId = s.TenantId AND tu.UserId = COALESCE(s.LoginWrittenBy, s.CreatedBy)
              LEFT JOIN tenancy.Users u ON u.UserId = tu.UserId
              WHERE s.TenantId = @Tenant AND s.TargetType = @Target AND s.ScopeName = @Scope AND COALESCE(s.LoginWrittenAt, s.CreatedAsLoginAt) IS NOT NULL;",
            tenantId, targetType, scopeName))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                at = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
                by = reader.IsDBNull(1) ? "Unknown user" : reader.GetString(1);
            }
        }

        var rows = new List<LoginUsageRow>();
        await using (var command = Command(
            connection,
            @"SELECT DISTINCT c.ConnectionId, c.Name, d.EngineType, d.Provider, CASE WHEN r.Status = N'Active' THEN N'Approved' ELSE N'WaitingForApproval' END
              FROM connectors.ConnectionRevisions r
              INNER JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              WHERE r.TenantId = @Tenant AND r.Status IN (N'Active', N'Draft') AND r.CredentialTargetType = @Target AND r.CredentialScopeName = @Scope
              ORDER BY c.Name;",
            tenantId, targetType, scopeName))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new LoginUsageRow(reader.GetGuid(0), reader.GetString(1), TypeKey(reader.GetString(2), reader.GetString(3)), null, reader.GetString(4), "connection"));
            }
        }

        await using (var command = Command(
            connection,
            @"SELECT DISTINCT c.ConnectionId, c.Name, d.EngineType, d.Provider, p.Name, CASE WHEN lr.Status = N'Approved' THEN N'Approved' ELSE N'WaitingForApproval' END, l.ProjectId
              FROM connectors.ProjectConnectionLinkRevisions lr
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = lr.LinkId AND l.RemovedAt IS NULL
              INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId AND c.TenantId = l.TenantId
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId
              WHERE lr.TenantId = @Tenant AND lr.Status IN (N'Approved', N'Pending') AND lr.CredentialTargetType = @Target AND lr.CredentialScopeName = @Scope
              ORDER BY c.Name, p.Name;",
            tenantId, targetType, scopeName))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new LoginUsageRow(reader.GetGuid(0), reader.GetString(1), TypeKey(reader.GetString(2), reader.GetString(3)), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), "link", reader.IsDBNull(6) ? null : reader.GetGuid(6)));
            }
        }

        return new LoginUsage(at, by, rows);
    }

    /// <summary>The connection type key of a definition's engine and provider (the same rule as the connection list: rest-api, sql-server, else the engine name in lower case).</summary>
    /// <param name="engine">The engine type.</param>
    /// <param name="provider">The provider.</param>
    /// <returns>The type key.</returns>
    private static string TypeKey(string engine, string provider) =>
        engine == "HttpApi" ? "rest-api" : engine == "Relational" && provider == "SqlServer" ? "sql-server" : engine.ToLowerInvariant();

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
        command.Parameters.Add(new SqlParameter("@Target", SqlDbType.NVarChar, 100) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@Scope", SqlDbType.NVarChar, 200) { Value = scopeName });
        return command;
    }
}
