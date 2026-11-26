// File: SqlCredentialScopeCatalog.cs
// The SQL implementation of ICredentialScopeCatalog: one read-only, parameterised statement over registry.AllowedCredentialScopes (the platform list), security.TenantCredentialScopes (the caller's tenant's own registered logins, build-browser-connection-wizard A3) and connectors.ConnectionRevisions, filtered by tenant in SQL.
// It never reads the Credential Broker or a vault (the picker shows names only, never a secret or a vault path).

using AgentPlatform.CredentialHosts.Application;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads the credential scope catalog from SQL Server.</summary>
public sealed class SqlCredentialScopeCatalog : ICredentialScopeCatalog
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the catalog reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialScopeCatalog(Func<string> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: select the platform scopes UNION the caller's tenant's own registered scopes (security.TenantCredentialScopes; another tenant's rows never appear), optionally one target type, with the count of the tenant's Active revisions that use each; order most used first, then by target type and name.</remarks>
    public async Task<IReadOnlyList<CredentialScopeCatalogEntry>> ListAsync(Guid tenantId, string? targetType, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT s.TargetType, s.ScopeName,
       (SELECT COUNT(*) FROM connectors.ConnectionRevisions r
         WHERE r.TenantId = @TenantId AND r.Status = N'Active' AND r.CredentialTargetType = s.TargetType AND r.CredentialScopeName = s.ScopeName) AS ActiveUse
FROM (SELECT TargetType, ScopeName FROM registry.AllowedCredentialScopes
      UNION
      SELECT TargetType, ScopeName FROM security.TenantCredentialScopes WHERE TenantId = @TenantId) s
WHERE @TargetType IS NULL OR s.TargetType = @TargetType;";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = (object?)targetType ?? DBNull.Value });
        var scopes = new List<CredentialScopeCatalogEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            scopes.Add(new CredentialScopeCatalogEntry(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return scopes
            .OrderByDescending(s => s.ActiveConnectionCount)
            .ThenBy(s => s.TargetType, StringComparer.Ordinal)
            .ThenBy(s => s.ScopeName, StringComparer.Ordinal)
            .ToList();
    }
}
