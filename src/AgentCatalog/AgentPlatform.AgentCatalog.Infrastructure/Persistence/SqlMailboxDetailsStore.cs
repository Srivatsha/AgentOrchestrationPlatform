// File: SqlMailboxDetailsStore.cs
// SQL Server persistence of a Mailbox connection's DETAILS for the connection wizard's save and approval (build-email-intake deliverable 1; threat model email-intake.md 5.2)
// over connectors.MailboxConnectionDetails (migration 0059). Two helpers on the CALLER's open connection and transaction: UpsertAsync writes the details of the Draft revision
// inside the wizard's one save transaction (lock order connection, revision, details; the table's trigger refuses a revision that is not a Draft of the same tenant), and
// ReadInAsync reads them for the approval bundle so the revision hash and the approver's diff cover them. Every statement filters by tenant in SQL. There is no secret column.
// Parameterized SQL only.

using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Reads and writes mailbox connection details inside a caller's transaction.</summary>
internal static class SqlMailboxDetailsStore
{
    /// <summary>Reads the details of a revision.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The details, or null when the revision has none (not a mailbox connection).</returns>
    internal static async Task<MailboxDetailsRecord?> ReadInAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT Protocol, ServerName, Port, SecurityMode, MailboxAddress, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress FROM connectors.MailboxConnectionDetails WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R;",
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new MailboxDetailsRecord(
                reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetBoolean(5) && !reader.IsDBNull(6) && !reader.IsDBNull(7) && !reader.IsDBNull(8) && !reader.IsDBNull(9)
                    ? new MailboxSendRecord(reader.GetString(6), reader.GetInt32(7), reader.GetString(8), reader.GetString(9))
                    : null)
            : null;
    }

    /// <summary>Writes the details of a Draft revision in the caller's transaction.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The save transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The Draft revision.</param>
    /// <param name="details">The validated details.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>Steps: update the revision's details row; when none was updated insert it (the trigger refuses a non-Draft revision or a foreign tenant).</remarks>
    internal static async Task UpsertAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, Guid revisionId, MailboxDetailsRecord details, CancellationToken cancellationToken)
    {
        var parameters = new (string Name, object? Value)[]
        {
            ("@T", tenantId), ("@C", connectionId), ("@R", revisionId), ("@Pr", details.Protocol), ("@S", details.Server), ("@P", details.Port), ("@Sm", details.Security), ("@M", details.MailboxAddress),
            ("@Se", details.Send is not null), ("@SS", details.Send?.SmtpServer), ("@SP", details.Send?.SmtpPort), ("@SSec", details.Send?.SmtpSecurity), ("@SA", details.Send?.SendAs),
        };
        int updated;
        await using (var update = SqlCatalogSupport.Command(
            connection, transaction,
            @"UPDATE connectors.MailboxConnectionDetails SET Protocol = @Pr, ServerName = @S, Port = @P, SecurityMode = @Sm, MailboxAddress = @M,
                SendEnabled = @Se, SmtpServer = @SS, SmtpPort = @SP, SmtpSecurity = @SSec, SendAsAddress = @SA
              WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R;",
            parameters))
        {
            updated = await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        if (updated == 0)
        {
            await using var insert = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, MailboxAddress, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress)
                  VALUES (@T, @C, @R, @Pr, @S, @P, @Sm, @M, @Se, @SS, @SP, @SSec, @SA);",
                parameters);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
