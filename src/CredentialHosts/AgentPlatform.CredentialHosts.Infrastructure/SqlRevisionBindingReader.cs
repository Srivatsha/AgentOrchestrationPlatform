// File: SqlRevisionBindingReader.cs
// The SQL reader behind ICredentialHostPolicy (owner decision 2026-11-20; build-destination-simplification; used by the Credential Broker, the Runner and the Platform API, each with its own
// platform connection string). Read-only, parameterised, explicit SqlDbType, no AddWithValue. Everything it returns is read from rows, never from a request:
//   * the revision's own destination: its relational details (server and port), else its mailbox details (IMAP server and port; Graph is graph.microsoft.com:443), else its base URL;
//   * whether the revision has a Pending submission (a later save supersedes it by trigger, so Pending means "the current content was put to a second person");
//   * the scope's BOUND destinations (decision D1, ScopeBoundElsewhere; SE-D01 and SE-D02): the destination of every OTHER revision of the tenant on the same credential pair that
//     was ever activated (Status Active or Superseded; the 0045 check constraint guarantees ActivatedBy/ActivatedAt for exactly those), on ANY connection, ARCHIVED INCLUDED, plus
//     every other Draft whose Pending submission was made no later than this revision's own ("first claim wins until approval");
//   * whether any revision of the tenant references a credential pair at all (decision D2, a run lease that names no connection).
// A stored destination that no longer normalises is returned as null (fail closed: it never equals a real destination, so it never lets a Draft through).
// Any SQL failure propagates: the policy turns it into an Unavailable refusal.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads a connection revision's credential binding facts from SQL Server.</summary>
public sealed class SqlRevisionBindingReader : IRevisionBindingReader
{
    private const string GraphHost = "graph.microsoft.com";

    private const string DestinationColumns = @"
       r.CredentialTargetType AS TargetType, r.CredentialScopeName AS ScopeName, r.BaseUrl AS BaseUrl,
       rd.ServerName AS RelServer, rd.Port AS RelPort,
       md.Protocol AS MailProtocol, md.ServerName AS MailServer, md.Port AS MailPort";

    private const string DestinationJoins = @"
LEFT JOIN connectors.RelationalConnectionDetails rd ON rd.TenantId = r.TenantId AND rd.ConnectionId = r.ConnectionId AND rd.RevisionId = r.RevisionId
LEFT JOIN connectors.MailboxConnectionDetails md ON md.TenantId = r.TenantId AND md.ConnectionId = r.ConnectionId AND md.RevisionId = r.RevisionId";

    private readonly Func<string> _connectionString;
    private readonly ILogger<SqlRevisionBindingReader> _logger;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time (so a vault overlay applied after registration is honoured).</param>
    /// <param name="logger">Logs the count of unnormalisable stored destinations only.</param>
    public SqlRevisionBindingReader(Func<string> connectionString, ILogger<SqlRevisionBindingReader> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Select the revision of the tenant (and its non-archived connection) with its relational and mailbox details left-joined, and the time of its Pending submission (if any). None: return null.
    /// 2. When the revision carries a credential pair, select the scope's bound destinations: every OTHER revision of the tenant for the same pair (target type and scope compared with an
    ///    EXPLICIT case-insensitive collation, like the Broker's vault path that lower-cases both, so a case variant can never hide a binding) that is Active or Superseded (ever activated),
    ///    on any connection whether archived or not, or that is a Draft with a Pending submission made no later than this revision's own (all of them when this revision has none).
    /// 3. Normalise every destination with the shared normaliser; one that fails is null.
    /// </remarks>
    public async Task<RevisionBinding?> ReadAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        string status;
        Row own;
        DateTime? submittedAt;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = @"
SELECT r.Status AS Status," + DestinationColumns + @",
       (SELECT MIN(s.SubmittedAt) FROM connectors.ConnectionSubmissions s WHERE s.ConnectionId = r.ConnectionId AND s.RevisionId = r.RevisionId AND s.Status = N'Pending') AS OpenSubmittedAt
FROM connectors.ConnectionRevisions r
JOIN connectors.Connections c ON c.TenantId = r.TenantId AND c.ConnectionId = r.ConnectionId" + DestinationJoins + @"
WHERE r.TenantId = @TenantId AND r.RevisionId = @RevisionId AND c.ArchivedAt IS NULL;";
            command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            command.Parameters.Add(new SqlParameter("@RevisionId", SqlDbType.UniqueIdentifier) { Value = revisionId });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            status = reader.GetString(0);
            own = ReadRow(reader, 1);
            submittedAt = reader.IsDBNull(9) ? null : reader.GetDateTime(9);
        }

        var others = new List<CredentialHost?>();
        if (own.TargetType is not null && own.ScopeName is not null)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT" + DestinationColumns + @"
FROM connectors.ConnectionRevisions r" + DestinationJoins + @"
WHERE r.TenantId = @TenantId AND r.RevisionId <> @RevisionId
  AND r.CredentialTargetType COLLATE Latin1_General_CI_AS = @TargetType AND r.CredentialScopeName COLLATE Latin1_General_CI_AS = @ScopeName
  AND (r.Status IN (N'Active', N'Superseded')
       OR (r.Status = N'Draft' AND EXISTS (
            SELECT 1 FROM connectors.ConnectionSubmissions s
            WHERE s.TenantId = r.TenantId AND s.ConnectionId = r.ConnectionId AND s.RevisionId = r.RevisionId AND s.Status = N'Pending'
              AND (@OwnSubmittedAt IS NULL OR s.SubmittedAt <= @OwnSubmittedAt))));";
            command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            command.Parameters.Add(new SqlParameter("@RevisionId", SqlDbType.UniqueIdentifier) { Value = revisionId });
            command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = own.TargetType });
            command.Parameters.Add(new SqlParameter("@ScopeName", SqlDbType.NVarChar, 100) { Value = own.ScopeName });
            command.Parameters.Add(new SqlParameter("@OwnSubmittedAt", SqlDbType.DateTime2) { Value = (object?)submittedAt ?? DBNull.Value });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                others.Add(Normalise(ReadRow(reader, 0)));
            }
        }

        var destination = Normalise(own);
        if (destination is null || others.Any(o => o is null))
        {
            _logger.LogError("A stored connection destination does not normalise; it is treated as a mismatch (fail closed).");
        }

        return new RevisionBinding(status, own.TargetType, own.ScopeName, destination, submittedAt is not null, others);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one existence query over every revision of the tenant (any status, any connection, archived included) comparing the pair with an explicit case-insensitive collation.</remarks>
    public async Task<bool> IsScopeReferencedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM connectors.ConnectionRevisions
    WHERE TenantId = @TenantId AND CredentialTargetType COLLATE Latin1_General_CI_AS = @TargetType AND CredentialScopeName COLLATE Latin1_General_CI_AS = @ScopeName) THEN 1 ELSE 0 END;";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@ScopeName", SqlDbType.NVarChar, 100) { Value = scopeName });
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>The raw destination columns of one revision row.</summary>
    private sealed record Row(string? TargetType, string? ScopeName, string BaseUrl, string? RelServer, int? RelPort, string? MailProtocol, string? MailServer, int? MailPort);

    /// <summary>Reads the destination columns starting at an ordinal.</summary>
    /// <param name="reader">The reader positioned on a row.</param>
    /// <param name="start">The ordinal of the first destination column.</param>
    /// <returns>The raw row.</returns>
    private static Row ReadRow(SqlDataReader reader, int start) => new(
        reader.IsDBNull(start) ? null : reader.GetString(start),
        reader.IsDBNull(start + 1) ? null : reader.GetString(start + 1),
        reader.GetString(start + 2),
        reader.IsDBNull(start + 3) ? null : reader.GetString(start + 3),
        reader.IsDBNull(start + 4) ? null : reader.GetInt32(start + 4),
        reader.IsDBNull(start + 5) ? null : reader.GetString(start + 5),
        reader.IsDBNull(start + 6) ? null : reader.GetString(start + 6),
        reader.IsDBNull(start + 7) ? null : reader.GetInt32(start + 7));

    /// <summary>Turns a raw row into a normalised destination.</summary>
    /// <param name="row">The raw row.</param>
    /// <returns>The destination, or null when it does not normalise.</returns>
    /// <remarks>Steps: relational details win; then mailbox details (IMAP server and port, or Graph's fixed host); else the base URL.</remarks>
    private static CredentialHost? Normalise(Row row)
    {
        if (row.RelServer is not null)
        {
            return CredentialHostNormalizer.FromServer(row.RelServer, row.RelPort ?? 1433).Value;
        }

        if (row.MailProtocol is not null)
        {
            return string.Equals(row.MailProtocol, "graph", StringComparison.OrdinalIgnoreCase)
                ? CredentialHostNormalizer.FromServer(GraphHost, 443).Value
                : CredentialHostNormalizer.FromServer(row.MailServer, row.MailPort ?? 993).Value;
        }

        return Uri.TryCreate(row.BaseUrl, UriKind.Absolute, out var uri) ? CredentialHostNormalizer.FromUrl(uri).Value : null;
    }
}
