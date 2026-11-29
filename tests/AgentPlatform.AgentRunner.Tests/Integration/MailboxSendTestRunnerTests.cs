// File: MailboxSendTestRunnerTests.cs
// build-send-email-step, revision cycle 2: "Send a test email to me" end to end in the Runner's half, with REAL classes: the real IntakeService and SQL stores request the job (seeded Dev Tenant, seeded user
// Aaron Author: no tenant, user or database is created), the real SqlMailboxJobStore claims it, the real MailboxJobService hands it to the real MailboxSendTestRunner, which composes with the real
// OutgoingMailComposer and sends through the real SmtpMailSender (MailKit) to a fake SMTP listener on loopback port 62591 (STARTTLS with a pinned self-signed certificate, the Development option). Only the Broker
// lease (a scripted credential source: the Broker's own SendTest rules are proved in the CredentialBroker tests against the real Broker host) and the platform audit writer (a recording double: the record shape is
// proved against the real catalog in EmailSendAuditTests) are doubles. Proved: the one message goes From the approved Send as address to the signed-in user's OWN address only, with the fixed subject and text and
// no Bcc; the email.sent record is Granted BEFORE the connection with test=true and the caller's user id and no run, node or project; every failure (lease refused, login refused, server refused, audit down) is a stable
// result code with the right audit outcome, nothing is sent when it must not be, nothing is retried, and the lease is always given back.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Data;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.EmailIntake.Tests;
using AgentPlatform.TestShared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>The SendTest job through the real request, claim, job service, runner and SMTP adapter.</summary>
public sealed class MailboxSendTestRunnerTests : IAsyncLifetime
{
    private static readonly string ConnectionString = SqlTestSupport.ConnectionString;

    private readonly List<Guid> _jobs = new();
    private FakeSmtpServer _smtp = null!;
    private SendEmailSeed _seed = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        _smtp = new FakeSmtpServer(62591);
        _seed = await SendEmailSeed.CreateAsync(ConnectionString, smtpServer: "127.0.0.1", smtpPort: _smtp.Port);
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await _smtp.DisposeAsync();
        await _seed.DisposeAsync();
        foreach (var job in _jobs)
        {
            await using var connection = new SqlConnection(ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM intake.MailboxJobs WHERE JobId = @J;";
            command.Parameters.AddWithValue("@J", job);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The one message goes to the signed-in user's own address only, from the approved Send as address, with the fixed text; the record is Granted before the connection and marks the test and the caller; the lease is given back.</summary>
    [Fact]
    public async Task Sends_OneFixedMessage_ToTheCallersOwnAddress_Only()
    {
        var logins = new ScriptedJobLogins();
        var audit = new RecordingEmailAudit();

        var job = await RunAsync(logins, audit);

        Assert.Equal(("Completed", "OK"), (job.Status, job.ResultCode));
        var mail = Assert.Single(_smtp.Received);
        Assert.Equal("ap-robot@corp.example", mail.MailFrom);
        Assert.Equal(new[] { "aaron.author@agentplatform.local" }, mail.Recipients);
        Assert.Equal(FakeSmtpServer.User, mail.AuthenticatedUser);
        Assert.Contains("Subject: " + MailboxSendTestRunner.Subject, mail.Data, StringComparison.Ordinal);
        Assert.Contains("This is a test email sent from a connection page", mail.Data, StringComparison.Ordinal);
        Assert.Contains("Auto-Submitted: auto-generated", mail.Data, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bcc:", mail.Data, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cc:", mail.Data, StringComparison.OrdinalIgnoreCase);

        var request = Assert.Single(logins.Requests);
        Assert.Equal((SendEmailSeed.TenantId, (Guid?)_jobs[0], _seed.ConnectionId, _seed.RevisionId, _seed.ScopeName), (request.TenantId, request.MailboxJobId, request.Connection.ConnectionId, request.Connection.RevisionId, request.Connection.ScopeName));
        Assert.Equal(("127.0.0.1", _smtp.Port, "startTls"), (request.Connection.Target.Server, request.Connection.Target.Port, request.Connection.Target.Security));
        Assert.Equal(1, logins.Disposed);

        var (record, required) = Assert.Single(audit.Records);
        Assert.True(required);
        Assert.Null(record.ReasonCode);
        Assert.True(record.IsTest);
        Assert.Equal(SendEmailSeed.MakerId, record.CallerUserId);
        Assert.Equal((SendEmailSeed.TenantId, Guid.Empty, (string?)null, (Guid?)null, _seed.ConnectionId), (record.TenantId, record.RunId, record.NodeId, record.ProjectId, record.ConnectionId));
        Assert.Equal((1, (string?)"aaron.author@agentplatform.local", (string?)null, (string?)null), (record.RecipientCount, record.To, record.Cc, record.Bcc));
        Assert.DoesNotContain("marker-smtp-password", record.To + record.RecipientListSha256, StringComparison.Ordinal);
    }

    /// <summary>A refused lease is the job's result code, audited Denied with test=true; nothing connects and no Granted record exists.</summary>
    [Fact]
    public async Task LeaseRefused_StableCode_AuditedDenied_NothingSent()
    {
        var audit = new RecordingEmailAudit();

        var job = await RunAsync(new ScriptedJobLogins { RefuseWith = "LEASE_UNAVAILABLE" }, audit);

        Assert.Equal("LEASE_UNAVAILABLE", job.ResultCode);
        Assert.Equal(0, _smtp.Connections);
        var (record, required) = Assert.Single(audit.Records);
        Assert.False(required);
        Assert.Equal(("LOGIN_REFUSED", true, SendEmailSeed.MakerId), (record.ReasonCode, record.IsTest, record.CallerUserId));
        Assert.Equal(AgentPlatform.Audit.Domain.AuditOutcome.Denied, EmailSendAudit.OutcomeOf(record.ReasonCode));
    }

    /// <summary>A wrong login (the server answers 535) is AUTH_FAILED: audited Granted first, then Error; one connection attempt only (no retry); the lease is given back.</summary>
    [Fact]
    public async Task WrongLogin_AuthFailed_NoRetry_LeaseReturned()
    {
        var logins = new ScriptedJobLogins { Password = "wrong" };
        var audit = new RecordingEmailAudit();

        var job = await RunAsync(logins, audit);

        Assert.Equal("AUTH_FAILED", job.ResultCode);
        Assert.Empty(_smtp.Received);
        Assert.Equal(1, _smtp.Connections);
        Assert.Equal(1, logins.Disposed);
        Assert.Equal(new[] { (string?)null, "AUTH_FAILED" }, audit.Records.Select(r => r.Record.ReasonCode).ToArray());
        Assert.All(audit.Records, r => Assert.True(r.Record.IsTest && r.Record.CallerUserId == SendEmailSeed.MakerId));
    }

    /// <summary>The server refuses the recipient: SEND_REFUSED, nothing delivered, Granted then Error.</summary>
    [Fact]
    public async Task ServerRefusesTheRecipient_SendRefused()
    {
        _smtp.RefuseRecipient = "aaron.author@agentplatform.local";
        var audit = new RecordingEmailAudit();

        var job = await RunAsync(new ScriptedJobLogins(), audit);

        Assert.Equal("SEND_REFUSED", job.ResultCode);
        Assert.Empty(_smtp.Received);
        Assert.Equal(new[] { (string?)null, "SEND_REFUSED" }, audit.Records.Select(r => r.Record.ReasonCode).ToArray());
    }

    /// <summary>When the required audit write fails nothing is sent (AUDIT_FAILED) and the lease is still given back.</summary>
    [Fact]
    public async Task AuditDown_NothingSent_AuditFailed()
    {
        var logins = new ScriptedJobLogins();
        var audit = new RecordingEmailAudit { ThrowOnRequired = new InvalidOperationException("audit store down") };

        var job = await RunAsync(logins, audit);

        Assert.Equal("AUDIT_FAILED", job.ResultCode);
        Assert.Equal(0, _smtp.Connections);
        Assert.Equal(1, logins.Disposed);
    }

    /// <summary>A host that composed no SendTest runner completes the job PROTOCOL_ERROR and sends nothing.</summary>
    [Fact]
    public async Task NoRunnerOnTheHost_ProtocolError_NothingSent()
    {
        var job = await RunAsync(new ScriptedJobLogins(), new RecordingEmailAudit(), withRunner: false);

        Assert.Equal("PROTOCOL_ERROR", job.ResultCode);
        Assert.Equal(0, _smtp.Connections);
    }

    /// <summary>The runner refuses a job that is not a SendTest job or has no connection view (a programming error, never a send).</summary>
    [Fact]
    public async Task Runner_RejectsAJobWithoutItsSnapshot()
    {
        var runner = new MailboxSendTestRunner(new ScriptedJobLogins(), new RecordingSender(), new RecordingEmailAudit(), NullLogger<MailboxSendTestRunner>.Instance);
        var plain = new MailboxJob(Guid.NewGuid(), SendEmailSeed.TenantId, MailboxJobKinds.Test, null);

        await Assert.ThrowsAsync<ArgumentException>(() => runner.RunAsync(plain, CancellationToken.None));
    }

    /// <summary>Requests the job through the real service, claims and runs it through the real job service, and reads the finished job back. A claim takes the oldest Pending job database-wide and another session's Runner may poll the same shared test database, so a lost race is retried with a fresh request (at most five times).</summary>
    private async Task<MailboxJobView> RunAsync(ScriptedJobLogins logins, RecordingEmailAudit audit, bool withRunner = true)
    {
        var options = new EmailIntakeOptions();
        options.Development.AllowLoopback = true;
        options.Development.PinnedSpkiSha256 = _smtp.SpkiSha256;
        var sender = new AgentPlatform.EmailIntake.MailKit.SmtpMailSender(new MailboxTargetPolicy(options, "Development"));
        var runner = withRunner ? new MailboxSendTestRunner(logins, sender, audit, NullLogger<MailboxSendTestRunner>.Instance) : null;
        var jobs = new SqlMailboxJobStore(() => ConnectionString);
        var service = new MailboxJobService(jobs, logins, Array.Empty<IMailboxClientFactory>(), NullLogger<MailboxJobService>.Instance, runner);
        var api = new IntakeService(new SqlIntakeApiStore(() => ConnectionString), new Caller(), new NoIntakeAudit());

        var ours = $"{Environment.MachineName}:{Environment.ProcessId}";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var requested = await api.RequestJobAsync(_seed.ConnectionId, "sendTest", CancellationToken.None);
            await ExpireOtherPendingAsync(requested.JobId);
            await service.RunOnceAsync(CancellationToken.None);
            var view = await api.GetJobAsync(_seed.ConnectionId, requested.JobId, CancellationToken.None);
            if (await ClaimedByAsync(requested.JobId) == ours && view.Status == "Completed")
            {
                _jobs.Add(requested.JobId);
                return view;
            }

            // another session's Runner won the claim (it polls this shared database): forget its attempt and ask again
            logins.Requests.Clear();
            await DeleteJobAsync(requested.JobId);
        }

        throw new InvalidOperationException("Another Runner on the shared test database kept winning the claim.");
    }

    /// <summary>Reads which Runner instance claimed a job.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The instance name, or null when unclaimed.</returns>
    private static async Task<string?> ClaimedByAsync(Guid job)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ClaimedBy FROM intake.MailboxJobs WHERE JobId = @J;";
        command.Parameters.AddWithValue("@J", job);
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>Expires every other Pending job in the test database (a claim takes the oldest Pending job database-wide).</summary>
    /// <param name="keep">The keep.</param>
    private static async Task ExpireOtherPendingAsync(Guid keep)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE intake.MailboxJobs SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE Status = N'Pending' AND JobId <> @J;";
        command.Parameters.AddWithValue("@J", keep);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Deletes a job row (cleanup, or after another Runner won the claim).</summary>
    /// <param name="job">The job.</param>
    private static async Task DeleteJobAsync(Guid job)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM intake.MailboxJobs WHERE JobId = @J;";
        command.Parameters.AddWithValue("@J", job);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The validated caller of the route service: the seeded Dev Tenant and Aaron Author.</summary>
    private sealed class Caller : IIntakeCallerContext
    {
        public Guid TenantId => SendEmailSeed.TenantId;

        public Guid UserId => SendEmailSeed.MakerId;

        /// <inheritdoc/>
        public Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult(true);

        /// <inheritdoc/>
        public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    /// <summary>The intake audit of the route service is not under test here (SendTestJobTests records it); this accepts and drops it.</summary>
    private sealed class NoIntakeAudit : IIntakeAudit
    {
        /// <inheritdoc/>
        public Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken) => Task.CompletedTask;

        /// <inheritdoc/>
        public Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>A job credential source with a scripted answer: leases the fake server's login (or a chosen one), or refuses with a code; records the requests and the lease disposals.</summary>
    private sealed class ScriptedJobLogins : IIntakeCredentialSource
    {
        public string? RefuseWith { get; set; }

        public string Password { get; set; } = FakeSmtpServer.Password;

        public List<IntakeCredentialRequest> Requests { get; } = new();

        public int Disposed { get; private set; }

        /// <inheritdoc/>
        /// <remarks>Steps: record the request; refuse with the scripted code, or lease the login of the fake server with a lease that counts its disposal.</remarks>
        public Task<IntakeCredentialResult> AcquireAsync(IntakeCredentialRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (RefuseWith is not null)
            {
                return Task.FromResult(new IntakeCredentialResult(null, RefuseWith));
            }

            var credential = new MailboxCredential(new Dictionary<string, string> { ["username"] = FakeSmtpServer.User, ["password"] = Password });
            return Task.FromResult(new IntakeCredentialResult(new Lease(this, credential), null));
        }

        private sealed class Lease : IIntakeCredentialLease
        {
            private readonly ScriptedJobLogins _owner;

            /// <summary>Creates the lease.</summary>
            /// <param name="owner">The owner.</param>
            /// <param name="credential">The credential.</param>
            public Lease(ScriptedJobLogins owner, MailboxCredential credential)
            {
                _owner = owner;
                Credential = credential;
            }

            public MailboxCredential Credential { get; }

            /// <summary>Counts the disposal and clears the credential.</summary>
            public ValueTask DisposeAsync()
            {
                _owner.Disposed++;
                Credential.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
