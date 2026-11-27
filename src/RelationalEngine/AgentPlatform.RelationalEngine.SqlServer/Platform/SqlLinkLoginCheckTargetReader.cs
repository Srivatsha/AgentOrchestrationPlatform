// File: SqlLinkLoginCheckTargetReader.cs
// The SQL implementation of ILinkLoginCheckTargetReader over the PLATFORM database (build-project-connections-b, slice L2). One parameterised, read-only statement filtered by tenant in SQL. It joins the
// claimed job to its connection (Active pointer, not archived), its link revision (same tenant, Pending or Approved, has a pair) and that revision's link (of this connection, not removed). No row is
// null; there is no other signal. It returns no secret: ids and the pair's pointer only.

using AgentPlatform.RelationalEngine.Application.Details;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Reads the link revision's frozen pair for a Running LinkLoginCheck job from the platform database.</summary>
public sealed class SqlLinkLoginCheckTargetReader : ILinkLoginCheckTargetReader
{
    private const string Select = @"
SELECT lr.LinkId, lr.RevisionId, lr.CredentialTargetType, lr.CredentialScopeName
FROM connectors.RelationalIntrospectionJobs j
JOIN connectors.Connections cn ON cn.TenantId = j.TenantId AND cn.ConnectionId = j.ConnectionId
JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.TenantId = j.TenantId AND lr.RevisionId = j.LinkRevisionId
JOIN connectors.ProjectConnectionLinks l ON l.TenantId = lr.TenantId AND l.LinkId = lr.LinkId
WHERE j.JobId = @J AND j.TenantId = @T AND j.ConnectionId = @C AND j.RevisionId = @R
  AND j.JobKind = N'LinkLoginCheck' AND j.Status = N'Running'
  AND cn.ArchivedAt IS NULL AND cn.ActiveRevisionId = j.RevisionId
  AND l.ConnectionId = j.ConnectionId AND l.RemovedAt IS NULL
  AND lr.[Status] IN (N'Pending', N'Approved')
  AND lr.CredentialTargetType IS NOT NULL AND lr.CredentialScopeName IS NOT NULL;";

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string (never logged).</param>
    public SqlLinkLoginCheckTargetReader(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open the platform database and run the one parameterised statement filtered by job, tenant, connection and revision.
    /// 2. No row (unknown, foreign, not Running, not a LinkLoginCheck, revision not Active, link of another connection, link removed, revision not Pending or Approved, no pair) is null.
    /// 3. Map the row to the record.
    /// </remarks>
    public async Task<LinkLoginCheckTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Select;
        command.Parameters.Add(new SqlParameter { ParameterName = "@J", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = jobId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@T", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = tenantId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@C", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = connectionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@R", SqlDbType = System.Data.SqlDbType.UniqueIdentifier, Value = revisionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new LinkLoginCheckTarget(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3))
            : null;
    }
}
