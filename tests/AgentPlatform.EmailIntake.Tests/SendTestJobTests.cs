// File: SendTestJobTests.cs
// build-send-email-step, revision cycle 2: "Send a test email to me", the SendTest mailbox job, through the REAL IntakeService, the REAL SQL stores and the REAL job claim over the test database
// (migration 0079 applied), inside the seeded Dev Tenant with the seeded user Aaron Author (SendEmailSeed: no tenant, user or database is created; the job rows these tests add are removed at the end).
// Proved here: the request copies the connection's APPROVED SMTP details from the Active revision and the SIGNED-IN user's own address from the user record into the job row (the request carries
// nothing else); a connection that is not approved, not set up to send, in another tenant, or a caller with no address on record is refused with a stable code and a plain sentence and is audited as
// email.sent Denied with test=true and the caller's user id; the claim returns the SMTP snapshot as the dial target; a finished job carries the plain sentence of its code; the database refuses a
// SendTest row without its snapshot and a snapshot on another kind. The Runner's half (lease, SMTP, audit) is proved in the Runner's MailboxSendTestRunnerTests.

using System.Data;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.TestShared;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>The send-test request, claim and result over the real stores. Shares the "Dispatcher" collection with the Test and Discover job tests: a claim takes the oldest Pending job database-wide, so classes that claim must not run at the same time.</summary>
[Collection("Dispatcher")]
public sealed class SendTestJobTests
{
    private const string Server = "smtp.sendtest.example";

    /// <summary>Builds the real route service over the real SQL store for a tenant and user.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="user">The user.</param>
    /// <param name="audit">The audit.</param>
    /// <returns>The service.</returns>
    private static IntakeService Service(Guid tenant, Guid user, RecordingAudit audit) =>
        new(new SqlIntakeApiStore(() => IntakeHarness.ConnectionString), new FakeCaller(tenant, user), audit);

    /// <summary>Reads one value for a job.</summary>
    /// <param name="sql">The sql.</param>
    /// <param name="job">The job.</param>
    /// <returns>The value.</returns>
    private static Task<T> Scalar<T>(string sql, Guid job) => IntakeHarness.ScalarAsync<T>(sql, c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = job);

    /// <summary>Requests a send-test job and claims it. A claim takes the oldest Pending job database-wide, and another session's Runner may poll the same shared test database, so when it won the race this job is removed and the request is made again (at most five times).</summary>
    private static async Task<(MailboxJobView Job, MailboxJob? Claimed)> RequestAndClaimAsync(IntakeService service, SqlMailboxJobStore store, Guid connectionId)
    {
        MailboxJobView job = null!;
        MailboxJob? claimed = null;
        for (var attempt = 0; attempt < 5 && (claimed is null || claimed.JobId != job.JobId); attempt++)
        {
            if (job is not null)
            {
                await Remove(job.JobId);
            }

            job = await service.RequestJobAsync(connectionId, "sendTest", CancellationToken.None);
            await MailboxJobs.ExpireOtherPendingAsync(job.JobId);
            claimed = await store.ClaimNextAsync("send-test", CancellationToken.None);
        }

        return (job, claimed);
    }

    /// <summary>Deletes a job row (cleanup).</summary>
    /// <param name="job">The job.</param>
    private static Task Remove(Guid job) => IntakeHarness.ExecAsync("DELETE FROM intake.MailboxJobs WHERE JobId = @J;", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = job);

    /// <summary>The request copies the Active revision's approved SMTP details and the caller's own address (from tenancy.Users) into the job; the audit is test.requested Granted for kind MailboxSendTest.</summary>
    [Fact]
    public async Task Request_CopiesTheApprovedSmtpDetails_AndTheCallersOwnAddress()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var audit = new RecordingAudit();

        var job = await Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, audit).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None);
        try
        {
            Assert.Equal((MailboxJobKinds.SendTest, "Pending"), (job.Kind, job.Status));
            var row = await Scalar<string>("SELECT (SELECT Kind, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress, RecipientAddress, RequestedBy, RevisionId, Protocol, ServerName FROM intake.MailboxJobs WHERE JobId = @J FOR JSON PATH, INCLUDE_NULL_VALUES);", job.JobId);
            Assert.Contains("\"Kind\":\"SendTest\"", row, StringComparison.Ordinal);
            Assert.Contains($"\"SmtpServer\":\"{Server}\",\"SmtpPort\":587,\"SmtpSecurity\":\"startTls\",\"SendAsAddress\":\"ap-robot@corp.example\"", row, StringComparison.Ordinal);
            Assert.Contains("\"RecipientAddress\":\"aaron.author@agentplatform.local\"", row, StringComparison.Ordinal);
            Assert.Contains($"\"RequestedBy\":\"{SendEmailSeed.MakerId}\"", row, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"\"RevisionId\":\"{seed.RevisionId}\"", row, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("\"Protocol\":null,\"ServerName\":null", row, StringComparison.Ordinal);

            var granted = Assert.Single(audit.Records, r => r.EventType == IntakeAuditEvents.TestRequested);
            Assert.Equal((IntakeAuditEvents.Granted, "MailboxSendTest", "Active", job.JobId), (granted.Outcome, (string?)granted.Attributes["kind"], (string?)granted.Attributes["revisionState"], (Guid?)granted.Attributes["testId"]));
            Assert.True(granted.UserActor);
        }
        finally
        {
            await Remove(job.JobId);
        }
    }

    /// <summary>A required audit write that fails creates no job (the request is audited before the row exists).</summary>
    [Fact]
    public async Task Request_FailedRequiredAudit_CreatesNoJob()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var before = await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.MailboxJobs WHERE ConnectionId = @C;", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = seed.ConnectionId);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, new RecordingAudit { FailRequired = true }).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));

        Assert.Equal(before, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.MailboxJobs WHERE ConnectionId = @C;", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = seed.ConnectionId));
    }

    /// <summary>A connection that is not set up to send is refused (409 SEND_NOT_ENABLED with a plain sentence), audited email.sent Denied with test=true and the caller's id; no job is written.</summary>
    [Fact]
    public async Task SendingOff_Refused409_AuditedDenied()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, sendEnabled: false);
        var audit = new RecordingAudit();

        var refusal = await Assert.ThrowsAsync<IntakeConflictException>(() => Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, audit).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));

        Assert.Equal(SendTestCodes.SendNotEnabled, refusal.Code);
        Assert.Contains("not set up to send email", SendTestText.For(refusal.Code), StringComparison.Ordinal);
        AssertDenied(audit, seed.ConnectionId, SendTestCodes.SendNotEnabled, SendEmailSeed.MakerId);
        await AssertNoSendTestJobAsync(seed.ConnectionId);
    }

    /// <summary>A connection with no Active revision (only a Draft) is refused 409 CONNECTION_NOT_APPROVED, audited Denied.</summary>
    [Fact]
    public async Task NotApproved_Refused409_AuditedDenied()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var connection = Guid.NewGuid();
        var revision = Guid.NewGuid();
        await seed.ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connection), ("@T", SendEmailSeed.TenantId), ("@D", seed.DefinitionId), ("@N", "send-test-draft-" + connection.ToString("N")), ("@U", SendEmailSeed.MakerId));
        try
        {
            await seed.ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', @S, @A);",
                ("@R", revision), ("@C", connection), ("@T", SendEmailSeed.TenantId), ("@S", seed.ScopeName), ("@A", SendEmailSeed.MakerId));
            var audit = new RecordingAudit();

            var refusal = await Assert.ThrowsAsync<IntakeConflictException>(() => Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, audit).RequestJobAsync(connection, "sendTest", CancellationToken.None));

            Assert.Equal(SendTestCodes.ConnectionNotApproved, refusal.Code);
            Assert.Contains("not been approved", SendTestText.For(refusal.Code), StringComparison.Ordinal);
            AssertDenied(audit, connection, SendTestCodes.ConnectionNotApproved, SendEmailSeed.MakerId);
            await AssertNoSendTestJobAsync(connection);
        }
        finally
        {
            await seed.ExecAsync("DELETE FROM connectors.ConnectionRevisions WHERE ConnectionId = @C; DELETE FROM connectors.Connections WHERE ConnectionId = @C;", ("@C", connection));
        }
    }

    /// <summary>A caller with no address on record (a user id that is not a member of the tenant) is refused 409 USER_EMAIL_MISSING with a plain sentence, audited Denied; the recipient is never taken from anywhere else.</summary>
    [Fact]
    public async Task CallerWithNoAddressOnRecord_Refused409_AuditedDenied()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var stranger = Guid.NewGuid();
        var audit = new RecordingAudit();

        var refusal = await Assert.ThrowsAsync<IntakeConflictException>(() => Service(SendEmailSeed.TenantId, stranger, audit).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));

        Assert.Equal(SendTestCodes.UserEmailMissing, refusal.Code);
        Assert.Contains("no email address on record", SendTestText.For(refusal.Code), StringComparison.Ordinal);
        AssertDenied(audit, seed.ConnectionId, SendTestCodes.UserEmailMissing, stranger);
        await AssertNoSendTestJobAsync(seed.ConnectionId);
    }

    /// <summary>Another tenant's caller gets the same 404 as for a missing connection (no hint that it exists), audited Denied NOT_FOUND.</summary>
    [Fact]
    public async Task ForeignTenant_404_AuditedDenied()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var audit = new RecordingAudit();

        await Assert.ThrowsAsync<IntakeNotFoundException>(() => Service(Guid.NewGuid(), SendEmailSeed.MakerId, audit).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, audit).RequestJobAsync(Guid.NewGuid(), "sendTest", CancellationToken.None));

        Assert.Equal(2, audit.Records.Count(r => r.EventType == IntakeAuditEvents.EmailSent && r.ReasonCode == "NOT_FOUND" && r.Outcome == IntakeAuditEvents.Denied));
        await AssertNoSendTestJobAsync(seed.ConnectionId);
    }

    /// <summary>F8: while a SendTest job of the connection is Pending or Running a second request is refused (IntakeRateLimitedException TEST_RATE_LIMITED, the plain sentence), audited email.sent Denied test=true with NO connectors.test.requested Granted record, and no second job row is written.</summary>
    /// <remarks>Steps: request a job; ask again while Pending (refused); mark the job Running (claimed) and ask again (refused); count the rows (one).</remarks>
    [Fact]
    public async Task SecondRequest_WhileOneIsPendingOrRunning_Refused429_AuditedDenied_NoSecondJob()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var first = await Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, new RecordingAudit()).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None);
        try
        {
            var audit = new RecordingAudit();
            var refusal = await Assert.ThrowsAsync<IntakeRateLimitedException>(() => Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, audit).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));

            Assert.Equal(SendTestCodes.TestRateLimited, refusal.Code);
            Assert.Equal("A test email is already being sent. Wait for it to finish.", SendTestText.For(refusal.Code));
            AssertDenied(audit, seed.ConnectionId, SendTestCodes.TestRateLimited, SendEmailSeed.MakerId);
            Assert.DoesNotContain(audit.Records, r => r.EventType == IntakeAuditEvents.TestRequested);

            await IntakeHarness.ExecAsync("UPDATE intake.MailboxJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'f8' WHERE JobId = @J;", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = first.JobId);
            await Assert.ThrowsAsync<IntakeRateLimitedException>(() => Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, new RecordingAudit()).RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None));

            Assert.Equal(1, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.MailboxJobs WHERE ConnectionId = @C AND Kind = N'SendTest';", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = seed.ConnectionId));
        }
        finally
        {
            await Remove(first.JobId);
        }
    }

    /// <summary>F8: a finished job (Completed, then Expired) does not block a new request.</summary>
    /// <remarks>Steps: request a job and complete it; request again (accepted); expire that one; request again (accepted); remove all three.</remarks>
    [Fact]
    public async Task FinishedJob_DoesNotBlockANewRequest()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var service = Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, new RecordingAudit());
        var jobs = new List<Guid>();
        try
        {
            var first = await service.RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None);
            jobs.Add(first.JobId);
            await IntakeHarness.ExecAsync("UPDATE intake.MailboxJobs SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK' WHERE JobId = @J;", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = first.JobId);

            var second = await service.RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None);
            jobs.Add(second.JobId);
            await IntakeHarness.ExecAsync("UPDATE intake.MailboxJobs SET Status = N'Expired', CompletedAt = SYSUTCDATETIME() WHERE JobId = @J;", c => c.Parameters.Add("@J", SqlDbType.UniqueIdentifier).Value = second.JobId);

            var third = await service.RequestJobAsync(seed.ConnectionId, "sendTest", CancellationToken.None);
            jobs.Add(third.JobId);
            Assert.Equal("Pending", third.Status);
        }
        finally
        {
            foreach (var job in jobs)
            {
                await Remove(job);
            }
        }
    }

    /// <summary>The Runner's claim returns the job with the SMTP snapshot as the dial target (never the IMAP details), the recipient and the requesting user; completing it makes a polled job carry the plain sentence of its code.</summary>
    [Fact]
    public async Task Claim_ReturnsTheSmtpSnapshot_AndTheFinishedJobCarriesAPlainMessage()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        var service = Service(SendEmailSeed.TenantId, SendEmailSeed.MakerId, new RecordingAudit());
        var store = new SqlMailboxJobStore(() => IntakeHarness.ConnectionString);
        var (job, claimed) = await RequestAndClaimAsync(service, store, seed.ConnectionId);
        try
        {
            Assert.NotNull(claimed);
            Assert.Equal((job.JobId, MailboxJobKinds.SendTest), (claimed!.JobId, claimed.Kind));
            Assert.Equal(new SendTestFacts(Server, 587, "startTls", "ap-robot@corp.example", "aaron.author@agentplatform.local", SendEmailSeed.MakerId), claimed.SendTest);
            Assert.Equal((Server, 587, "startTls"), (claimed.Connection!.Target.Server, claimed.Connection.Target.Port, claimed.Connection.Target.Security));
            Assert.Equal((seed.ConnectionId, seed.RevisionId, seed.ScopeName), (claimed.Connection.ConnectionId, claimed.Connection.RevisionId, claimed.Connection.ScopeName));

            await store.CompleteAsync(job.JobId, new MailboxJobOutcome("OK", null, null, null), CancellationToken.None);
            var done = await service.GetJobAsync(seed.ConnectionId, job.JobId, CancellationToken.None);
            Assert.Equal(("Completed", "OK"), (done.Status, done.ResultCode));
            Assert.Contains("test email was sent to your own address", done.Message, StringComparison.Ordinal);
        }
        finally
        {
            await Remove(job.JobId);
        }
    }

    /// <summary>The database refuses a SendTest row without its snapshot, and an SMTP snapshot on a Test row (CK_MailboxJobs_SendTest).</summary>
    [Fact]
    public async Task Database_RefusesAnInconsistentSnapshot()
    {
        await using var seed = await SendEmailSeed.CreateAsync(IntakeHarness.ConnectionString, smtpServer: Server);
        const string Insert = "INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress, RecipientAddress) VALUES (@J, @T, @C, @R, @K, @U, @S, @P, @Sec, @From, @To);";
        foreach (var (kind, snapshot) in new[] { ("SendTest", false), ("Test", true) })
        {
            var id = Guid.NewGuid();
            var ex = await Assert.ThrowsAsync<SqlException>(() => seed.ExecAsync(
                Insert, ("@J", id), ("@T", SendEmailSeed.TenantId), ("@C", seed.ConnectionId), ("@R", seed.RevisionId), ("@K", kind), ("@U", SendEmailSeed.MakerId),
                ("@S", snapshot ? Server : null), ("@P", snapshot ? 587 : null), ("@Sec", snapshot ? "startTls" : null), ("@From", snapshot ? "a@b.example" : null), ("@To", snapshot ? "c@d.example" : null)));
            Assert.Contains("CK_MailboxJobs_SendTest", ex.Message, StringComparison.Ordinal);
        }

        var unknown = await Assert.ThrowsAsync<SqlException>(() => seed.ExecAsync(Insert, ("@J", Guid.NewGuid()), ("@T", SendEmailSeed.TenantId), ("@C", seed.ConnectionId), ("@R", seed.RevisionId), ("@K", "Purge"), ("@U", SendEmailSeed.MakerId), ("@S", null), ("@P", null), ("@Sec", null), ("@From", null), ("@To", null)));
        Assert.Contains("CK_MailboxJobs_Kind", unknown.Message, StringComparison.Ordinal);
    }

    /// <summary>The plain sentences never hold an address, a server answer or a secret, and an unknown code has a safe generic sentence.</summary>
    [Theory]
    [InlineData("OK")]
    [InlineData("CONNECTION_NOT_APPROVED")]
    [InlineData("SEND_NOT_ENABLED")]
    [InlineData("USER_EMAIL_MISSING")]
    [InlineData("HOST_MISMATCH")]
    [InlineData("LEASE_UNAVAILABLE")]
    [InlineData("AUTH_FAILED")]
    [InlineData("SEND_REFUSED")]
    [InlineData("OUTCOME_UNKNOWN")]
    [InlineData("SOMETHING_NEW")]
    public void Text_IsPlain(string code)
    {
        var text = SendTestText.For(code);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain('@', text);
        Assert.Null(SendTestText.For(null));
    }

    /// <summary>Asserts the one email.sent record of a refusal: Denied, the reason, written as the user, with test=true, the caller's id and no address attribute.</summary>
    /// <param name="audit">The audit.</param>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="reason">The reason.</param>
    /// <param name="caller">The caller.</param>
    private static void AssertDenied(RecordingAudit audit, Guid connectionId, string reason, Guid caller)
    {
        var record = Assert.Single(audit.Records, r => r.EventType == IntakeAuditEvents.EmailSent);
        Assert.Equal((IntakeAuditEvents.Denied, reason, true), (record.Outcome, record.ReasonCode, record.UserActor));
        Assert.Equal(connectionId, record.Attributes["connectionId"]);
        Assert.Equal(true, record.Attributes["test"]);
        Assert.Equal(caller, record.Attributes["callerUserId"]);
        Assert.DoesNotContain(record.Attributes.Keys, k => k is "to" or "cc" or "bcc" or "recipient" or "address");
    }

    /// <summary>Asserts the connection has no SendTest job row.</summary>
    /// <param name="connectionId">The connection id.</param>
    private static async Task AssertNoSendTestJobAsync(Guid connectionId) =>
        Assert.Equal(0, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.MailboxJobs WHERE ConnectionId = @C AND Kind = N'SendTest';", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = connectionId));
}
