// File: MailboxSendTestRunner.cs
// The Runner's half of "Send a test email to me" (build-send-email-step, revision cycle 2). A SendTest mailbox job is claimed by MailboxJobService, which hands it here. The job row holds, copied by
// the Platform API when the user asked: the connection's APPROVED SMTP details (server, port, security, Send as) and the signed-in user's OWN address (read from the user record). Nothing here
// reads a recipient, a host or a message from anywhere else.
//   1. The message is composed by the SAME rules as the workflow step (OutgoingMailComposer): From is the approved Send as address, the only recipient is the user's own address, the subject and the
//      plain-text body are fixed texts (no HTML, no attachment, no Cc or Bcc, no Reply-To).
//   2. The login is leased through IIntakeCredentialSource for THIS job (POST /credentials/probe with the job id): the Broker reads the job itself, applies the MailboxSend host decision to the job's
//      SMTP snapshot on the connection's ACTIVE revision, and issues the connection's own login. The source compares the approved server and port with the one to be dialled and checks the
//      username and password shape. A refusal is the job's result code and is audited Denied.
//   3. The email.sent record is written BEFORE the connection is opened (Granted, REQUIRED: a failed write means nothing is sent), with test=true and the signed-in user's id as callerUserId, no run,
//      no node and no project. A refusal before sending is Denied; a failure after it is Error (EmailSendAudit.OutcomeOf), both best effort.
//   4. ONE send through the same IMailSender (SmtpMailSender: bound host, TLS rules, no retry). The lease is revoked on every path. There is no retry: a second attempt would be a second email.
// The job's result is OK or one stable code; the Platform API turns it into a plain sentence (SendTestText). No address, server answer, secret or vault path is logged or returned.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

/// <summary>Runs one claimed SendTest job.</summary>
public sealed class MailboxSendTestRunner : IMailboxSendTestRunner
{
    /// <summary>The fixed subject of the test message.</summary>
    public const string Subject = "Test email from the Agent Platform";

    /// <summary>The fixed plain-text body of the test message (no workflow data, no address, no secret).</summary>
    public const string Body = "This is a test email sent from a connection page of the Agent Platform.\n\nIt was sent to your own address because you asked to test that this connection can send email. No action is needed.";

    private readonly IIntakeCredentialSource _credentials;
    private readonly IMailSender _sender;
    private readonly IEmailSendAudit _audit;
    private readonly ILogger<MailboxSendTestRunner> _logger;

    /// <summary>Creates the runner.</summary>
    /// <param name="credentials">The job credential source (Broker probe lease for the job).</param>
    /// <param name="sender">The one SMTP seam (SmtpMailSender).</param>
    /// <param name="audit">The email.sent audit.</param>
    /// <param name="logger">Logs ids and codes only.</param>
    public MailboxSendTestRunner(IIntakeCredentialSource credentials, IMailSender sender, IEmailSendAudit audit, ILogger<MailboxSendTestRunner> logger)
    {
        _credentials = credentials;
        _sender = sender;
        _audit = audit;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Compose the fixed message from the snapshot (a problem: audited Denied with its code, outcome = that code, nothing leased).
    /// 2. Lease the job's login (a refusal: audited Denied, outcome = the refusal code).
    /// 3. Write the required email.sent record (Granted, test=true, callerUserId); a failure returns AUDIT_FAILED and sends nothing.
    /// 4. Send once; a failure is audited Error (or Denied for an authority code) with its stable code and returned as the outcome; success returns OK.
    /// 5. Dispose the lease on every path (clears the material, revokes at the Broker).
    /// </remarks>
    public async Task<MailboxJobOutcome> RunAsync(MailboxJob job, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var facts = job.SendTest ?? throw new ArgumentException("The job is not a SendTest job.", nameof(job));
        var connection = job.Connection ?? throw new ArgumentException("The job has no connection view.", nameof(job));
        var clock = Stopwatch.StartNew();

        var draft = new OutgoingMailDraft(facts.SendAs, facts.Recipient, null, null, null, Subject, Body, OutgoingMailComposer.FormatPlain);
        if (!OutgoingMailComposer.TryCompose(draft, null, out var mail, out var problem) || mail is null)
        {
            var code = problem?.Code ?? OutgoingMailCodes.AddressInvalid;
            await RecordBestEffortAsync(job, connection, null, code, clock, cancellationToken).ConfigureAwait(false);
            return new MailboxJobOutcome(code, null, null, null);
        }

        var credential = await _credentials.AcquireAsync(new IntakeCredentialRequest(job.TenantId, Guid.Empty, Guid.Empty, connection, job.JobId), cancellationToken).ConfigureAwait(false);
        if (credential.Lease is not { } lease)
        {
            var refusal = credential.RefusalCode ?? "LEASE_UNAVAILABLE";
            await RecordBestEffortAsync(job, connection, mail, AuditReasonOf(refusal), clock, cancellationToken).ConfigureAwait(false);
            return new MailboxJobOutcome(refusal, null, null, null);
        }

        await using (lease.ConfigureAwait(false))
        {
            try
            {
                await _audit.RecordAsync(Build(job, connection, mail, null, clock), required: true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Send-test job {JobId} could not write its audit record ({FailureType}); nothing was sent.", job.JobId, ex.GetType().Name);
                return new MailboxJobOutcome("AUDIT_FAILED", null, null, null);
            }

            try
            {
                await _sender.SendAsync(new SmtpTarget(facts.SmtpServer, facts.SmtpPort, facts.SmtpSecurity), lease.Credential, mail, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var code = ex is MailboxException mailbox ? mailbox.Code : ex is OperationCanceledException ? MailboxErrorCodes.Timeout : MailboxErrorCodes.ProtocolError;
                _logger.LogWarning("Send-test job {JobId} failed with {Code}.", job.JobId, code);
                await RecordBestEffortAsync(job, connection, mail, code, clock, CancellationToken.None).ConfigureAwait(false);
                return new MailboxJobOutcome(code, null, null, null);
            }
        }

        _logger.LogInformation("Send-test job {JobId} sent one test email.", job.JobId);
        return new MailboxJobOutcome("OK", null, null, null);
    }

    /// <summary>The reason code the audit records for a lease refusal (the credential source's codes folded into the send step's vocabulary).</summary>
    /// <param name="refusal">The refusal code.</param>
    /// <returns>HOST_NOT_LISTED and HOST_MISMATCH stay; every other lease refusal is LOGIN_REFUSED (an authority refusal, audited Denied).</returns>
    private static string AuditReasonOf(string refusal) => refusal is "HOST_NOT_LISTED" or "HOST_MISMATCH" or "LOGIN_NOT_IN_VAULT" ? refusal : refusal is MailboxErrorCodes.SecretShapeInvalid ? refusal : "LOGIN_REFUSED";

    /// <summary>Writes a Denied or Error record; a failure is logged and swallowed (the job result stands).</summary>
    private async Task RecordBestEffortAsync(MailboxJob job, MailboxConnectionView connection, OutgoingMail? mail, string code, Stopwatch clock, CancellationToken cancellationToken)
    {
        try
        {
            await _audit.RecordAsync(Build(job, connection, mail, code, clock), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Send-test job {JobId} could not write its refusal audit record ({FailureType}).", job.JobId, ex.GetType().Name);
        }
    }

    /// <summary>Builds the record: the connection, the recipient count and addresses, test=true and the caller's user id; never a body, subject, secret or vault path.</summary>
    private static EmailSendAuditRecord Build(MailboxJob job, MailboxConnectionView connection, OutgoingMail? mail, string? code, Stopwatch clock) =>
        new(
            job.TenantId, Guid.Empty, null, null, connection.ConnectionId, null, null, code, (int)Math.Min(clock.ElapsedMilliseconds, int.MaxValue), mail?.RecipientCount ?? 0,
            EmailSendNodeExecutor.Joined(mail?.To), null, null, false, false, IsTest: true, CallerUserId: job.SendTest?.RequestedBy,
            RecipientListSha256: mail is null ? null : EmailSendNodeExecutor.ListHash(mail));
}
