// File: SqlRelationalLoginTargetReader.cs
// The SQL implementation of IRelationalLoginTargetReader over the PLATFORM database (WB-F01). One parameterised, read-only statement filtered by tenant in SQL; the Runner login source calls it
// for its own host decision on job leases. It returns no secret and no credential value: only the revision state, the credential pointer (target type and scope name) and the server and port.

using AgentPlatform.RelationalEngine.Application.Details;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Reads the login target (state, scope, server, port) of a revision from the platform database.</summary>
public sealed class SqlRelationalLoginTargetReader : IRelationalLoginTargetReader
{
    private const string Select = @"
SELECT r.Status, r.CredentialTargetType, r.CredentialScopeName, d.ServerName, d.Port
FROM connectors.RelationalConnectionDetails d
JOIN connectors.Connections c ON c.TenantId = d.TenantId AND c.ConnectionId = d.ConnectionId
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = d.ConnectionId AND r.RevisionId = d.RevisionId AND r.TenantId = d.TenantId
WHERE d.TenantId = @T AND d.ConnectionId = @C AND d.RevisionId = @R
  AND c.ArchivedAt IS NULL AND r.Status IN (N'Draft', N'Active');";

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string (never logged).</param>
    public SqlRelationalLoginTargetReader(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open the platform database and run the one parameterised statement filtered by tenant, connection and revision.
    /// 2. No row (foreign, missing, archived, wrong revision, other status, no details) is null; there is no other signal.
    /// 3. Map the row to the record.
    /// </remarks>
    public async Task<RelationalLoginTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Select;
        command.Parameters.Add(new SqlParameter { ParameterName = "@T", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = tenantId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@C", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = connectionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@R", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = revisionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new RelationalLoginTarget(
            reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.GetInt32(4));
    }
}
