// File: MailboxJobService.cs
// The mailbox connection's Test and Discover jobs in the Runner (threat model 5.2; control EI-C03). The Platform API only inserts a job row with ids (connection,
// revision, kind); the Runner claims it here, leases the credential for THAT job (the Broker reads the job, revision and details itself and decides the host),
// connects through the same IMailboxClientFactory as intake (TLS, bound host, validated addresses), and records only codes and facts:
//   * Test: connect, authenticate, open INBOX, report KEYWORDS_SUPPORTED and MOVE (no message is read);
//   * Discover: the folder list (names only, at most 200, sanitised);
//   * SendTest (build-send-email-step): "Send a test email to me". The job row holds the connection's approved SMTP details and the requesting user's own address, both copied by the Platform
//     API; the Runner hands the job to IMailboxSendTestRunner (Runner infrastructure: Broker lease for MailboxSend, the same SMTP sender and compose rules, the email.sent audit). No IMAP
//     connection is made for it.
// The lease is revoked when the job ends on every path. A job older than five minutes that never finished is Expired.

using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>The kinds of mailbox job.</summary>
public static class MailboxJobKinds
{
    /// <summary>Test the connection.</summary>
    public const string Test = "Test";

    /// <summary>List the folders.</summary>
    public const string Discover = "Discover";

    /// <summary>Send one fixed test email to the requesting user's own address (build-send-email-step).</summary>
    public const string SendTest = "SendTest";
}

/// <summary>The snapshot a SendTest job carries (copied by the Platform API when the job was requested; never from a request field at run time).</summary>
/// <param name="SmtpServer">The connection's approved SMTP server.</param>
/// <param name="SmtpPort">The approved SMTP port.</param>
/// <param name="SmtpSecurity">startTls, implicitTls or none.</param>
/// <param name="SendAs">The approved From address.</param>
/// <param name="Recipient">The requesting user's own address (the only recipient).</param>
/// <param name="RequestedBy">The signed-in user who asked (recorded in the audit as callerUserId).</param>
public sealed record SendTestFacts(string SmtpServer, int SmtpPort, string SmtpSecurity, string SendAs, string Recipient, Guid RequestedBy);

/// <summary>Runs one claimed SendTest job (implemented in the Runner; the EmailIntake projects stay Broker-free and audit-port-free).</summary>
public interface IMailboxSendTestRunner
{
    /// <summary>Leases the login, composes and sends the fixed test message, audits it, and gives the lease back.</summary>
    /// <param name="job">The claimed SendTest job (its Connection view and SendTest facts are set).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>OK, or a stable code, as the job's outcome.</returns>
    Task<MailboxJobOutcome> RunAsync(MailboxJob job, CancellationToken cancellationToken);
}

/// <summary>A claimed mailbox job with the revision it tests.</summary>
/// <param name="JobId">The job.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="Kind">Test or Discover.</param>
/// <param name="Connection">The revision's view (Draft or Active), or null when the revision has no mailbox details.</param>
/// <param name="SendTest">A SendTest job's snapshot, or null for the other kinds.</param>
public sealed record MailboxJob(Guid JobId, Guid TenantId, string Kind, MailboxConnectionView? Connection, SendTestFacts? SendTest = null);

/// <summary>The outcome of a job.</summary>
/// <param name="ResultCode">OK or a code.</param>
/// <param name="KeywordsSupported">Test: keyword support, or null.</param>
/// <param name="MoveSupported">Test: MOVE support, or null.</param>
/// <param name="Folders">Discover: folder names, or null.</param>
public sealed record MailboxJobOutcome(string ResultCode, bool? KeywordsSupported, bool? MoveSupported, IReadOnlyList<string>? Folders);

/// <summary>The job rows (intake.MailboxJobs).</summary>
public interface IMailboxJobStore
{
    /// <summary>Expires jobs older than the lifetime that never finished.</summary>
    /// <param name="lifetime">The lifetime.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task ExpireStaleAsync(TimeSpan lifetime, CancellationToken cancellationToken);

    /// <summary>Claims the oldest Pending job.</summary>
    /// <param name="instance">The Runner instance name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The job, or null.</returns>
    Task<MailboxJob?> ClaimNextAsync(string instance, CancellationToken cancellationToken);

    /// <summary>Completes a Running job.</summary>
    /// <param name="jobId">The job.</param>
    /// <param name="outcome">The outcome.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task CompleteAsync(Guid jobId, MailboxJobOutcome outcome, CancellationToken cancellationToken);
}

/// <summary>Runs mailbox Test and Discover jobs.</summary>
public sealed class MailboxJobService
{
    /// <summary>A job not finished within this time is Expired.</summary>
    public static readonly TimeSpan JobLifetime = TimeSpan.FromMinutes(5);

    private readonly IMailboxJobStore _jobs;
    private readonly IIntakeCredentialSource _credentials;
    private readonly IEnumerable<IMailboxClientFactory> _factories;
    private readonly ILogger<MailboxJobService> _logger;
    private readonly IMailboxSendTestRunner? _sendTests;
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    /// <summary>Creates the service.</summary>
    /// <param name="jobs">The job store.</param>
    /// <param name="credentials">The credential source.</param>
    /// <param name="factories">The mailbox client factories.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="sendTests">The SendTest runner (build-send-email-step), or null on a host that cannot send (the job then completes PROTOCOL_ERROR).</param>
    public MailboxJobService(IMailboxJobStore jobs, IIntakeCredentialSource credentials, IEnumerable<IMailboxClientFactory> factories, ILogger<MailboxJobService> logger, IMailboxSendTestRunner? sendTests = null)
    {
        _sendTests = sendTests;
        _jobs = jobs;
        _credentials = credentials;
        _factories = factories;
        _logger = logger;
    }

    /// <summary>Claims and runs at most one job.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>1 when a job ran, else 0.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Expire stale jobs; claim the oldest Pending one.
    /// 1a. A SendTest job goes to the SendTest runner and is completed with its outcome (no IMAP connection, no folder or keyword facts).
    /// 2. No mailbox details on the revision: DETAILS_MISSING. Otherwise lease the job's credential (refusal: its code).
    /// 3. Connect; Test opens INBOX and reports the capabilities; Discover lists folders. A mailbox failure records its code; anything else PROTOCOL_ERROR.
    /// 4. Finally close the client and revoke the lease; complete the job.
    /// </remarks>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await _jobs.ExpireStaleAsync(JobLifetime, cancellationToken).ConfigureAwait(false);
        var job = await _jobs.ClaimNextAsync(_instance, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return 0;
        }

        _logger.LogInformation("Mailbox job {JobId} ({Kind}) claimed.", job.JobId, job.Kind);
        if (job.Kind == MailboxJobKinds.SendTest)
        {
            return await RunSendTestAsync(job, cancellationToken).ConfigureAwait(false);
        }

        var outcome = new MailboxJobOutcome("DETAILS_MISSING", null, null, null);
        IIntakeCredentialLease? lease = null;
        IMailboxClient? client = null;
        try
        {
            if (job.Connection is { } connection)
            {
                var credential = await _credentials.AcquireAsync(new IntakeCredentialRequest(job.TenantId, Guid.Empty, Guid.Empty, connection, job.JobId), cancellationToken).ConfigureAwait(false);
                if (credential.Lease is null)
                {
                    outcome = new MailboxJobOutcome(credential.RefusalCode ?? "LEASE_UNAVAILABLE", null, null, null);
                }
                else
                {
                    lease = credential.Lease;
                    var factory = _factories.FirstOrDefault(f => f.Supports(connection.Target.Protocol))
                        ?? throw new MailboxException(MailboxErrorCodes.ProviderDisabled);
                    client = await factory.ConnectAsync(connection.Target, lease.Credential, cancellationToken).ConfigureAwait(false);
                    if (job.Kind == MailboxJobKinds.Discover)
                    {
                        outcome = new MailboxJobOutcome("OK", null, null, await client.ListFoldersAsync(IntakeLimits.MaxFolders, cancellationToken).ConfigureAwait(false));
                    }
                    else
                    {
                        var state = await client.OpenFolderAsync("INBOX", cancellationToken).ConfigureAwait(false);
                        outcome = new MailboxJobOutcome("OK", state.KeywordsSupported, state.MoveSupported, null);
                    }
                }
            }
        }
        catch (MailboxException ex)
        {
            outcome = new MailboxJobOutcome(ex.Code, null, null, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Mailbox job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
            outcome = new MailboxJobOutcome(MailboxErrorCodes.ProtocolError, null, null, null);
        }
        finally
        {
            if (client is not null)
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }

            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }

        await _jobs.CompleteAsync(job.JobId, outcome, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Mailbox job {JobId} completed with {Code}.", job.JobId, outcome.ResultCode);
        return 1;
    }

    /// <summary>Runs a claimed SendTest job and completes it.</summary>
    /// <param name="job">The claimed job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>1 (a job ran).</returns>
    /// <remarks>
    /// Steps:
    /// 1. No runner on this host: PROTOCOL_ERROR; the snapshot or the connection view missing: DETAILS_MISSING (nothing is sent either way).
    /// 2. Otherwise the runner leases, sends and audits; any failure it did not map is PROTOCOL_ERROR (the exception type is logged, never a message).
    /// 3. Complete the job with the code. There is no retry: a second attempt would be a second email.
    /// </remarks>
    private async Task<int> RunSendTestAsync(MailboxJob job, CancellationToken cancellationToken)
    {
        MailboxJobOutcome outcome;
        try
        {
            outcome = _sendTests is null ? new MailboxJobOutcome(MailboxErrorCodes.ProtocolError, null, null, null)
                : job.SendTest is null || job.Connection is null ? new MailboxJobOutcome("DETAILS_MISSING", null, null, null)
                : await _sendTests.RunAsync(job, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Mailbox send-test job {JobId} raised {FailureType}.", job.JobId, ex.GetType().Name);
            outcome = new MailboxJobOutcome(MailboxErrorCodes.ProtocolError, null, null, null);
        }

        await _jobs.CompleteAsync(job.JobId, outcome, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Mailbox job {JobId} completed with {Code}.", job.JobId, outcome.ResultCode);
        return 1;
    }
}
