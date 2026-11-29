// File: SqlEmailSendStore.cs
// The SQL send-once record of the "Send email" step (build-send-email-step) over execution.EmailSends (migration 0078), and the read of the connection's approved send facts.
//   * ClaimAsync INSERTs a Sending row keyed by (RunId, NodeId, VisitCount). The unique constraint is the guard: a second caller (a crash re-run, a replay, a duplicated activity) hits it,
//     reads the row and gets the recorded outcome. A row still in Sending is "in doubt" and the step fails without sending (no duplicates, ever). There is no retry anywhere in this class.
//   * CompleteSentAsync / CompleteFailedAsync move the row out of Sending exactly once (the WHERE requires Status = Sending).
//   * SqlMailSendConnectionReader reads, fresh and in the run's tenant, the Active revision of the connection with its approved SMTP details.
// Parameterised SQL only, explicit SqlDbType, no AddWithValue. Nothing here holds or logs a login, an address, a subject or a body: the ResultJson column holds the step output exactly
// as returned, which the Runner already carries in its history.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Data;
using AgentPlatform.AgentRunner.Application.Interfaces;
using Microsoft.Data.SqlClient;

/// <summary>Reads and writes the send-once record.</summary>
public sealed class SqlEmailSendStore : IEmailSendStore
{
    private const int UniqueConstraintViolation = 2627;
    private const int UniqueIndexViolation = 2601;
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlEmailSendStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. INSERT the Sending row. Success: Claimed.
    /// 2. A unique-key violation means an earlier attempt exists: read its row. Sent returns the recorded output, Failed the recorded code, Sending is in doubt.
    /// 3. Any other failure propagates (the step fails and nothing is sent).
    /// </remarks>
    public async Task<EmailSendClaimResult> ClaimAsync(Guid tenantId, Guid runId, string nodeId, int visitCount, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = @"
INSERT INTO execution.EmailSends (TenantId, RunId, NodeId, VisitCount, ConnectionId, [Status])
VALUES (@TenantId, @RunId, @NodeId, @VisitCount, @ConnectionId, N'Sending');";
            insert.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            insert.Parameters.Add(new SqlParameter("@RunId", SqlDbType.UniqueIdentifier) { Value = runId });
            insert.Parameters.Add(new SqlParameter("@NodeId", SqlDbType.NVarChar, 100) { Value = nodeId });
            insert.Parameters.Add(new SqlParameter("@VisitCount", SqlDbType.Int) { Value = visitCount });
            insert.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return new EmailSendClaimResult(EmailSendClaim.Claimed);
        }
        catch (SqlException ex) when (ex.Number is UniqueConstraintViolation or UniqueIndexViolation)
        {
            await using var read = connection.CreateCommand();
            read.CommandText = "SELECT [Status], ResultJson, ErrorCode FROM execution.EmailSends WHERE TenantId = @TenantId AND RunId = @RunId AND NodeId = @NodeId AND VisitCount = @VisitCount;";
            read.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            read.Parameters.Add(new SqlParameter("@RunId", SqlDbType.UniqueIdentifier) { Value = runId });
            read.Parameters.Add(new SqlParameter("@NodeId", SqlDbType.NVarChar, 100) { Value = nodeId });
            read.Parameters.Add(new SqlParameter("@VisitCount", SqlDbType.Int) { Value = visitCount });
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                // The row vanished between the two statements (rows are never deleted by the application): treat it as in doubt rather than sending.
                return new EmailSendClaimResult(EmailSendClaim.InDoubt);
            }

            var status = reader.GetString(0);
            return status switch
            {
                "Sent" => new EmailSendClaimResult(EmailSendClaim.AlreadySent, reader.IsDBNull(1) ? null : reader.GetString(1)),
                "Failed" => new EmailSendClaimResult(EmailSendClaim.AlreadyFailed, ErrorCode: reader.IsDBNull(2) ? null : reader.GetString(2)),
                _ => new EmailSendClaimResult(EmailSendClaim.InDoubt),
            };
        }
    }

    /// <inheritdoc/>
    public async Task CompleteSentAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string messageId, int recipientCount, string resultJson, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE execution.EmailSends
SET [Status] = N'Sent', MessageId = @MessageId, RecipientCount = @RecipientCount, ResultJson = @ResultJson, CompletedAt = SYSUTCDATETIME(), LinkId = @LinkId, LinkRevisionId = @LinkRevisionId
WHERE RunId = @RunId AND NodeId = @NodeId AND VisitCount = @VisitCount AND [Status] = N'Sending';";
        AddKey(command, runId, nodeId, visitCount);
        command.Parameters.Add(new SqlParameter("@MessageId", SqlDbType.NVarChar, 998) { Value = messageId.Length > 998 ? messageId[..998] : messageId });
        command.Parameters.Add(new SqlParameter("@RecipientCount", SqlDbType.Int) { Value = recipientCount });
        command.Parameters.Add(new SqlParameter("@ResultJson", SqlDbType.NVarChar, -1) { Value = resultJson });
        command.Parameters.Add(new SqlParameter("@LinkId", SqlDbType.UniqueIdentifier) { Value = (object?)linkId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@LinkRevisionId", SqlDbType.UniqueIdentifier) { Value = (object?)linkRevisionId ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task CompleteFailedAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string errorCode, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE execution.EmailSends
SET [Status] = N'Failed', ErrorCode = @ErrorCode, CompletedAt = SYSUTCDATETIME(), LinkId = @LinkId, LinkRevisionId = @LinkRevisionId
WHERE RunId = @RunId AND NodeId = @NodeId AND VisitCount = @VisitCount AND [Status] = N'Sending';";
        AddKey(command, runId, nodeId, visitCount);
        command.Parameters.Add(new SqlParameter("@ErrorCode", SqlDbType.NVarChar, 60) { Value = errorCode.Length > 60 ? errorCode[..60] : errorCode });
        command.Parameters.Add(new SqlParameter("@LinkId", SqlDbType.UniqueIdentifier) { Value = (object?)linkId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@LinkRevisionId", SqlDbType.UniqueIdentifier) { Value = (object?)linkRevisionId ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds the key parameters of a row.</summary>
    private static void AddKey(SqlCommand command, Guid runId, string nodeId, int visitCount)
    {
        command.Parameters.Add(new SqlParameter("@RunId", SqlDbType.UniqueIdentifier) { Value = runId });
        command.Parameters.Add(new SqlParameter("@NodeId", SqlDbType.NVarChar, 100) { Value = nodeId });
        command.Parameters.Add(new SqlParameter("@VisitCount", SqlDbType.Int) { Value = visitCount });
    }
}

/// <summary>Reads the approved send facts of a mailbox connection from the platform database.</summary>
public sealed class SqlMailSendConnectionReader : IMailSendConnectionReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlMailSendConnectionReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>Steps: one query joining the non-archived connection of the tenant to its Active revision and that revision's mailbox details with SendEnabled = 1; no row is null. Nothing is cached.</remarks>
    public async Task<SendConnectionFacts?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT c.ConnectionId, c.Name, r.RevisionId, r.CredentialTargetType, r.CredentialScopeName, m.SmtpServer, m.SmtpPort, m.SmtpSecurity, m.SendAsAddress
FROM connectors.Connections c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.TenantId = c.TenantId AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active'
JOIN connectors.MailboxConnectionDetails m ON m.TenantId = c.TenantId AND m.ConnectionId = c.ConnectionId AND m.RevisionId = r.RevisionId AND m.SendEnabled = 1
WHERE c.TenantId = @TenantId AND c.ConnectionId = @ConnectionId AND c.ArchivedAt IS NULL
  AND r.CredentialTargetType IS NOT NULL AND r.CredentialScopeName IS NOT NULL AND m.SmtpServer IS NOT NULL AND m.SmtpPort IS NOT NULL AND m.SmtpSecurity IS NOT NULL AND m.SendAsAddress IS NOT NULL;";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new SendConnectionFacts(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetString(7), reader.GetString(8))
            : null;
    }
}
