// File: SqlMailboxJobStore.cs
// The SQL side of mailbox Test, Discover and SendTest jobs (control EI-C03). The Runner claims the oldest Pending job (UPDLOCK, READPAST: two Runners never claim the same
// row), reads the job's details SNAPSHOT (copied from the revision when the job was requested, EI-R01: the Broker decides on the same row, so a later edit of the
// Draft details cannot change the server the credential goes to), and completes it with a code, capability flags and a sanitised folder list. The Platform
// API's half (create a job with ids only, read its result) is SqlIntakeApiStore. MailboxJobHostedService drives MailboxJobService in the Runner.

using System.Data;
using System.Text.Json;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>The Runner's mailbox job store.</summary>
public sealed class SqlMailboxJobStore : IMailboxJobStore
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlMailboxJobStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task ExpireStaleAsync(TimeSpan lifetime, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.MailboxJobs SET Status = N'Expired', CompletedAt = SYSUTCDATETIME()
WHERE Status IN (N'Pending', N'Running') AND RequestedAt < DATEADD(SECOND, -@Seconds, SYSUTCDATETIME());";
        command.Add("@Seconds", SqlDbType.Int, (int)lifetime.TotalSeconds);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: claim the oldest Pending row (UPDLOCK, READPAST, ROWLOCK) and return it with the revision's credential pointer and the job's details snapshot; a SendTest job returns its SMTP snapshot, the recipient and the requesting user instead of IMAP details.</remarks>
    public async Task<MailboxJob?> ClaimNextAsync(string instance, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
DECLARE @Claimed TABLE (JobId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, ConnectionId UNIQUEIDENTIFIER, RevisionId UNIQUEIDENTIFIER, Kind NVARCHAR(20),
    Protocol NVARCHAR(10), ServerName NVARCHAR(253), Port INT, SecurityMode NVARCHAR(20), MailboxAddress NVARCHAR(320),
    SmtpServer NVARCHAR(253), SmtpPort INT, SmtpSecurity NVARCHAR(20), SendAsAddress NVARCHAR(320), RecipientAddress NVARCHAR(320), RequestedBy UNIQUEIDENTIFIER);
WITH next AS (SELECT TOP (1) * FROM intake.MailboxJobs WITH (UPDLOCK, READPAST, ROWLOCK) WHERE Status = N'Pending' ORDER BY RequestedAt)
UPDATE next SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Instance
OUTPUT inserted.JobId, inserted.TenantId, inserted.ConnectionId, inserted.RevisionId, inserted.Kind,
       inserted.Protocol, inserted.ServerName, inserted.Port, inserted.SecurityMode, inserted.MailboxAddress,
       inserted.SmtpServer, inserted.SmtpPort, inserted.SmtpSecurity, inserted.SendAsAddress, inserted.RecipientAddress, inserted.RequestedBy INTO @Claimed;
SELECT c.JobId, c.TenantId, c.Kind, c.ConnectionId, c.RevisionId, r.CredentialTargetType, r.CredentialScopeName, c.Protocol, c.ServerName, c.Port, c.SecurityMode, c.MailboxAddress,
       c.SmtpServer, c.SmtpPort, c.SmtpSecurity, c.SendAsAddress, c.RecipientAddress, c.RequestedBy
FROM @Claimed c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.RevisionId = c.RevisionId AND r.TenantId = c.TenantId;";
        command.Add("@Instance", SqlDbType.NVarChar, instance, 100);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (reader.GetString(2) == MailboxJobKinds.SendTest)
        {
            // build-send-email-step: a SendTest job dials the approved SMTP destination of its snapshot (never the IMAP details); the Broker decides on the same row.
            if (reader.IsDBNull(12) || reader.IsDBNull(13) || reader.IsDBNull(14) || reader.IsDBNull(15) || reader.IsDBNull(16) || reader.IsDBNull(5) || reader.IsDBNull(6))
            {
                return new MailboxJob(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), null);
            }

            var smtp = new SendTestFacts(reader.GetString(12), reader.GetInt32(13), reader.GetString(14), reader.GetString(15), reader.GetString(16), reader.GetGuid(17));
            var smtpView = new MailboxConnectionView(reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5), reader.GetString(6), new MailboxTarget(MailboxProtocols.Imap, smtp.SmtpServer, smtp.SmtpPort, smtp.SmtpSecurity, null));
            return new MailboxJob(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), smtpView, smtp);
        }

        MailboxConnectionView? view = reader.IsDBNull(7) || reader.IsDBNull(5) || reader.IsDBNull(6)
            ? null
            : new MailboxConnectionView(reader.GetGuid(3), reader.GetGuid(4), reader.GetString(5), reader.GetString(6),
                new MailboxTarget(reader.GetString(7), reader.NullableString(8), reader.GetInt32(9), reader.NullableString(10), reader.NullableString(11)));
        return new MailboxJob(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), view);
    }

    /// <inheritdoc/>
    public async Task CompleteAsync(Guid jobId, MailboxJobOutcome outcome, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.MailboxJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = @Code, KeywordsSupported = @Keywords, MoveSupported = @Move, FoldersJson = @Folders
WHERE JobId = @JobId AND Status = N'Running';";
        command.Add("@JobId", SqlDbType.UniqueIdentifier, jobId);
        command.Add("@Code", SqlDbType.NVarChar, outcome.ResultCode.Length > 40 ? outcome.ResultCode[..40] : outcome.ResultCode, 40);
        command.Add("@Keywords", SqlDbType.Bit, outcome.KeywordsSupported);
        command.Add("@Move", SqlDbType.Bit, outcome.MoveSupported);
        command.Add("@Folders", SqlDbType.NVarChar, outcome.Folders is null ? null : JsonSerializer.Serialize(outcome.Folders), -1);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Drives mailbox jobs in the Runner.</summary>
public sealed class MailboxJobHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<MailboxJobHostedService> _logger;
    private readonly bool _enabled;

    /// <summary>Creates the service.</summary>
    /// <param name="scopes">The scope factory.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="options">The options (EmailIntake:Enabled gates the loop).</param>
    public MailboxJobHostedService(IServiceScopeFactory scopes, ILogger<MailboxJobHostedService> logger, Microsoft.Extensions.Options.IOptions<EmailIntakeOptions> options)
    {
        _enabled = options.Value.Enabled;
        _scopes = scopes;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: loop: run jobs until none is waiting, then wait two seconds; failures are logged by type and the loop continues.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var ran = 0;
            try
            {
                using var scope = _scopes.CreateScope();
                ran = await scope.ServiceProvider.GetRequiredService<MailboxJobService>().RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError("Mailbox job pass failed ({FailureType}).", ex.GetType().Name);
            }

            if (ran == 0)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
