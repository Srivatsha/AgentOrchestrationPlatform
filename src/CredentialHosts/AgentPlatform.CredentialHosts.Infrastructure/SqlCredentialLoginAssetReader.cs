// File: SqlCredentialLoginAssetReader.cs
// The SQL implementation of ICredentialLoginAssetReader: read-only, parameterised and tenant-filtered statements over assets.Assets (Credential assets are AssetTypeId 5: a target type and
// a scope name, never a secret) and connectors.Connections / ConnectionRevisions / ProjectConnectionLinkRevisions (for the connection counts, which include live project links: build-project-
// connections D7). It returns names, ids and the asset's kind only. Creation goes through the Assets service's own application port (ICredentialLoginAssetCreator), never through this class.

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads Credential assets for the login routes.</summary>
public sealed class SqlCredentialLoginAssetReader : ICredentialLoginAssetReader
{
    // ConnectionCount: non-archived connections with an Active or Draft revision on the pair, plus non-archived connections whose live project link has an Approved or Pending revision that froze it.
    // ActiveConnectionCount (SE-L01 / D7): distinct connections (archived too) with an Active revision on the pair, plus connections whose live link has an APPROVED revision on the pair.
    private const string CredentialRows = @"
SELECT a.AssetId, a.Name, a.ProjectId, a.CredentialTargetType, a.CredentialScopeName,
       (SELECT COUNT(*) FROM (
            SELECT r.ConnectionId FROM connectors.ConnectionRevisions r
              INNER JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
             WHERE r.TenantId = a.TenantId AND c.ArchivedAt IS NULL AND r.Status IN (N'Active', N'Draft')
               AND r.CredentialTargetType = a.CredentialTargetType AND r.CredentialScopeName = a.CredentialScopeName
            UNION
            SELECT l.ConnectionId FROM connectors.ProjectConnectionLinkRevisions lr
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = lr.LinkId AND l.RemovedAt IS NULL
              INNER JOIN connectors.Connections c ON c.ConnectionId = l.ConnectionId AND c.TenantId = l.TenantId
             WHERE lr.TenantId = a.TenantId AND c.ArchivedAt IS NULL AND lr.Status IN (N'Approved', N'Pending')
               AND lr.CredentialTargetType = a.CredentialTargetType AND lr.CredentialScopeName = a.CredentialScopeName) x) AS ConnectionCount,
       (SELECT COUNT(*) FROM (
            SELECT r.ConnectionId FROM connectors.ConnectionRevisions r
              INNER JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
             WHERE r.TenantId = a.TenantId AND r.Status = N'Active'
               AND r.CredentialTargetType = a.CredentialTargetType AND r.CredentialScopeName = a.CredentialScopeName
            UNION
            SELECT l.ConnectionId FROM connectors.ProjectConnectionLinkRevisions lr
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = lr.LinkId AND l.RemovedAt IS NULL
             WHERE lr.TenantId = a.TenantId AND lr.Status = N'Approved'
               AND lr.CredentialTargetType = a.CredentialTargetType AND lr.CredentialScopeName = a.CredentialScopeName) y) AS ActiveConnectionCount,
       a.CredentialKind
FROM assets.Assets a
WHERE a.TenantId = @Tenant AND a.AssetTypeId = 5 AND a.CredentialTargetType IS NOT NULL AND a.CredentialScopeName IS NOT NULL";

    private readonly Func<string> _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialLoginAssetReader(Func<string> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: select the tenant's Credential assets of the target type with the count of non-archived connections whose Active or Draft revision uses the pair, and (SE-L01) the count of connections, archived ones too, whose Active revision uses it.</remarks>
    public async Task<IReadOnlyList<CredentialAssetRow>> ListAsync(Guid tenantId, string targetType, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CredentialRows + " AND a.CredentialTargetType = @Target;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Target", SqlDbType.NVarChar, 100) { Value = targetType });
        return await ReadAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the same statement filtered by the asset id AND the tenant; another tenant's asset and a non-Credential asset return null.</remarks>
    public async Task<CredentialAssetRow?> FindAsync(Guid tenantId, Guid assetId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CredentialRows + " AND a.AssetId = @Asset;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Asset", SqlDbType.UniqueIdentifier) { Value = assetId });
        return (await ReadAsync(command, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: look up the tenant-wide (ProjectId IS NULL) asset of the name, of any type.</remarks>
    public async Task<Guid?> FindTenantAssetIdByNameAsync(Guid tenantId, string name, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP (1) AssetId FROM assets.Assets WHERE TenantId = @Tenant AND ProjectId IS NULL AND Name = @Name;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Name", SqlDbType.NVarChar, 200) { Value = name });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: look up the asset of the tenant at exactly this scope (ProjectId equal, or IS NULL for tenant level), of any type.</remarks>
    public async Task<Guid?> FindAssetIdAsync(Guid tenantId, Guid? projectId, string name, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP (1) AssetId FROM assets.Assets WHERE TenantId = @Tenant AND Name = @Name AND ((ProjectId IS NULL AND @Project IS NULL) OR ProjectId = @Project);";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Project", SqlDbType.UniqueIdentifier) { Value = (object?)projectId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@Name", SqlDbType.NVarChar, 200) { Value = name });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered SELECT of the project's name (a missing project and another tenant's are both null).</remarks>
    public async Task<string?> FindProjectNameAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name FROM projects.Projects WHERE TenantId = @Tenant AND ProjectId = @Project;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Project", SqlDbType.UniqueIdentifier) { Value = projectId });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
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

    /// <summary>Reads Credential asset rows from a prepared command.</summary>
    /// <param name="command">The command (disposed by the caller's connection).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The rows.</returns>
    private static async Task<IReadOnlyList<CredentialAssetRow>> ReadAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<CredentialAssetRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new CredentialAssetRow(
                reader.GetGuid(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return rows;
    }
}
