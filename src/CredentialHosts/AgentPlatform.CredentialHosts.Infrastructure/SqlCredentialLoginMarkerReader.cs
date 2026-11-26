// File: SqlCredentialLoginMarkerReader.cs
// The SQL implementation of ICredentialLoginMarkerReader (build-browser-connection-wizard, revision cycle 1, SE-L01): reads "login replaced when, by whom" from
// security.TenantCredentialScopes (migration 0067) for ONE tenant-registered pair. One parameterised, tenant-filtered SELECT; the person is a DISPLAY NAME read through the tenant's own
// membership (never an e-mail address; a person who is no longer a member of the tenant shows as "Unknown user"). Nothing here touches the vault.

using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads the replaced marker of a credential pair.</summary>
public sealed class SqlCredentialLoginMarkerReader : ICredentialLoginMarkerReader
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialLoginMarkerReader(Func<string> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: select the tenant's scope row with LoginReplacedAt set and the replacer's display name through TenantUsers of the SAME tenant; no row (never replaced, a platform-list scope or another tenant's) answers null.</remarks>
    public async Task<CredentialLoginMarker?> FindAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT s.LoginReplacedAt, u.DisplayName
FROM security.TenantCredentialScopes s
LEFT JOIN tenancy.TenantUsers tu ON tu.TenantId = s.TenantId AND tu.UserId = s.LoginReplacedBy
LEFT JOIN tenancy.Users u ON u.UserId = tu.UserId
WHERE s.TenantId = @Tenant AND s.TargetType = @Target AND s.ScopeName = @Scope AND s.LoginReplacedAt IS NOT NULL;";
        command.Parameters.Add(new SqlParameter("@Tenant", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Target", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@Scope", SqlDbType.NVarChar, 40) { Value = scopeName });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var at = DateTime.SpecifyKind(reader.GetDateTime(0), DateTimeKind.Utc);
        return new CredentialLoginMarker(at, reader.IsDBNull(1) ? "Unknown user" : reader.GetString(1));
    }
}
