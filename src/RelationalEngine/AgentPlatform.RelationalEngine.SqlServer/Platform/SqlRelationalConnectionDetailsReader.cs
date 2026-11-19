// File: SqlRelationalConnectionDetailsReader.cs
// The SQL implementation of IRelationalConnectionDetailsReader over the PLATFORM database (connectors.RelationalConnectionDetails; threat model R27, R28, R29, E1).
// It lives in the SqlServer adapter project because that is the only engine project allowed to reference the SQL driver (R40, owner scope); the platform database
// is read with plain parameterised ADO.NET, like the sibling stores (SqlConnectionStore). Every statement filters by the caller's tenant IN SQL and joins the
// connection and revision rows, so:
//   * a foreign tenant's connection, a missing connection, an archived connection, a revision of another connection and a revision with no details are the SAME
//     null (R27/R28); the login source is therefore never reached for them;
//   * only a Draft or Active revision's details are readable (a checker tests a Draft before activating; a run uses the Active one); Superseded and Discarded
//     revisions answer null;
//   * the row holds no secret, and the returned ConnectionDetails type has no such field by construction.
// The connection string is the Runner's platform connection string; it is never logged.

using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Reads connection details by tenant, connection and revision from the platform database.</summary>
public sealed class SqlRelationalConnectionDetailsReader : IRelationalConnectionDetailsReader
{
    private const string Select = @"
SELECT d.ServerName, d.Port, d.DatabaseName, d.EncryptMode, d.TrustServerCertificate, d.ReadIntent, d.CostGuardMode, d.CostGuardLimit
FROM connectors.RelationalConnectionDetails d
JOIN connectors.Connections c ON c.TenantId = d.TenantId AND c.ConnectionId = d.ConnectionId
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = d.ConnectionId AND r.RevisionId = d.RevisionId AND r.TenantId = d.TenantId
WHERE d.TenantId = @T AND d.ConnectionId = @C AND d.RevisionId = @R
  AND c.ArchivedAt IS NULL AND r.Status IN (N'Draft', N'Active');";

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlRelationalConnectionDetailsReader(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open the platform database and run the one parameterised statement filtered by tenant, connection and revision.
    /// 2. No row (foreign, missing, archived, wrong revision, frozen-out status, no details) is null; there is no other signal.
    /// 3. Map the encrypt mode text to the enum; an unknown value (impossible through the foreign key) is treated as no details.
    /// </remarks>
    public async Task<ConnectionDetails?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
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

        var encrypt = reader.GetString(3) switch
        {
            "Optional" => (EncryptMode?)EncryptMode.Optional,
            "Mandatory" => EncryptMode.Mandatory,
            "Strict" => EncryptMode.Strict,
            _ => null,
        };
        var guard = reader.GetString(6) switch
        {
            "Default" => (CostGuardMode?)CostGuardMode.Default,
            "Custom" => CostGuardMode.Custom,
            "Off" => CostGuardMode.Off,
            _ => null,
        };
        return encrypt is null || guard is null
            ? null
            : new ConnectionDetails(
                reader.GetString(0), reader.GetInt32(1), reader.GetString(2), encrypt.Value, reader.GetBoolean(4), reader.GetBoolean(5),
                guard.Value, reader.IsDBNull(7) ? null : reader.GetInt32(7));
    }
}
