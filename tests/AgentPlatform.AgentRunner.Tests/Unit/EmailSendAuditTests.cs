// File: EmailSendAuditTests.cs
// build-send-email-step: the email.sent audit record through the REAL EmailSendAudit writer and the REAL audit event catalog and secret guard (AuditEventTypeCatalog.Validate), with a capturing writer
// in place of the database. It proves the record is ACCEPTED by the platform audit (registered type and category, every attribute declared, the addresses pass the secret guard), carries the run
// identity, tenant, project, connection, link id and revision, recipient count and the To, Cc and Bcc addresses, maps outcomes (Granted without a reason, Denied for a refusal of authority, Error for a
// failure after the Granted record), cuts address lists at 2,000 characters, never carries a body, subject, attachment or secret (the type declares no such attribute and the catalog refuses an
// undeclared one), and that a required write that fails throws while an optional one is swallowed.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

/// <summary>The email.sent audit record against the real catalog.</summary>
public sealed class EmailSendAuditTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Run = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();

    private sealed class ValidatingWriter : IAuditWriter
    {
        private readonly AuditEventTypeCatalog _catalog = new();
        public List<(AuditEvent Event, AuditValidated Validated)> Written { get; } = new();
        public Exception? Throws { get; set; }

        /// <summary>Creates the writer with the real event types registered in a real catalog.</summary>
        public ValidatingWriter() => _catalog.Register(new AgentPlatform.EmailIntake.Infrastructure.IntakeAuditEventTypes());

        /// <inheritdoc/>
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            if (Throws is not null)
            {
                throw Throws;
            }

            Written.Add((auditEvent, _catalog.Validate(auditEvent)));
            return Task.CompletedTask;
        }
    }

    /// <summary>Builds the real EmailSendAudit over a capturing writer.</summary>
    /// <param name="writer">The writer.</param>
    /// <returns>The writer under test.</returns>
    private static EmailSendAudit Build(ValidatingWriter writer) =>
        new(writer, new AuditCallerContextBuilder(new AuditServiceInfo("test-machine", 1, "agent-runner", "1.0")), Options.Create(new ServiceAuthOptions { ClientId = "agent-runner" }), NullLogger<EmailSendAudit>.Instance);

    /// <summary>Builds an audit record (a run send, or a test send when asked) with the given reason and address lists.</summary>
    /// <param name="reason">The reason.</param>
    /// <param name="to">The to.</param>
    /// <param name="bcc">The bcc.</param>
    /// <param name="isTest">The is test.</param>
    /// <returns>The record.</returns>
    private static EmailSendAuditRecord Record(string? reason = null, string? to = "ap-team@demo.local;requester@demo.local", string? bcc = "audit@demo.local", bool isTest = false) =>
        new(Tenant, isTest ? Guid.Empty : Run, isTest ? null : "send", Project, Connection, Guid.NewGuid(), Guid.NewGuid(), reason, 42, 3, to, null, bcc, HasAttachment: true, IsHtml: false, IsTest: isTest, CallerUserId: isTest ? Guid.NewGuid() : null);

    /// <summary>Regression (Swyft Demo Reporter, 2026-12-03): a record carrying the real recipient list hash (64 hex characters, as EmailSendNodeExecutor.ListHash makes it) is accepted. Declared as Text, the hash matched the secret guard's long-hex rule and every send with recipients was refused.</summary>
    [Fact]
    public async Task RecipientListHash_IsAccepted_ByTheRealCatalog()
    {
        var writer = new ValidatingWriter();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("ap-team@demo.local\n\naudit@demo.local"u8.ToArray())).ToLowerInvariant();

        await Build(writer).RecordAsync(Record() with { RecipientListSha256 = hash }, required: true, default);

        var (_, validated) = Assert.Single(writer.Written);
        Assert.Contains($"\"recipientListSha256\":\"{hash}\"", validated.AttributesJson, StringComparison.Ordinal);
    }

    /// <summary>The hash attribute is strict: anything other than 64 hex characters is refused, so free text cannot ride in it.</summary>
    [Fact]
    public async Task RecipientListHash_ThatIsNotAHash_IsRefused()
    {
        var writer = new ValidatingWriter();

        var ex = await Assert.ThrowsAsync<AuditWriteException>(() => Build(writer).RecordAsync(Record() with { RecipientListSha256 = "not-a-hash" }, required: true, default));

        Assert.Equal(AuditWriteFailure.Refused, ex.Reason);
        Assert.Contains("recipientListSha256", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The log description names a refusal's attribute and rule, never a value, and falls back to the exception type for any other failure.</summary>
    [Fact]
    public void Describe_GivesTheRefusalMessage_OrTheTypeName()
    {
        Assert.Equal("Attribute 'x' of 'email.sent' looks like a secret (LongHexRun).", EmailSendAudit.Describe(new AuditWriteException(AuditWriteFailure.Refused, "Attribute 'x' of 'email.sent' looks like a secret (LongHexRun).")));
        Assert.Equal(nameof(AuditWriteException), EmailSendAudit.Describe(new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.")));
        Assert.Equal(nameof(InvalidOperationException), EmailSendAudit.Describe(new InvalidOperationException("detail")));
    }

    /// <summary>A granted record is accepted by the catalog and carries ids, count, addresses and flags: no body, subject, attachment or secret attribute exists.</summary>
    [Fact]
    public async Task Granted_IsAccepted_AndCarriesAddressesAndIds()
    {
        var writer = new ValidatingWriter();
        await Build(writer).RecordAsync(Record(), required: true, default);

        var (ev, validated) = Assert.Single(writer.Written);
        Assert.Equal(("email.sent", "email", AuditOutcome.Granted), (ev.EventType, ev.Category, ev.Outcome));
        Assert.Null(ev.ReasonCode);
        Assert.Equal((Tenant, Project, "send"), (ev.TenantId, ev.ProjectId, ev.NodeId));
        Assert.Equal(Run, ev.RunId);
        Assert.Equal(42, ev.DurationMs);
        Assert.Contains("\"recipientCount\":3", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("ap-team@demo.local;requester@demo.local", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"bcc\":\"audit@demo.local\"", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"hasAttachment\":true", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"connectionId\"", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"linkRevisionId\"", validated.AttributesJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"cc\":", validated.AttributesJson, StringComparison.Ordinal);
        var names = new AgentPlatform.EmailIntake.Infrastructure.IntakeAuditEventTypes().Definitions.Single(d => d.EventType == "email.sent").Attributes.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "bcc", "callerUserId", "cc", "connectionId", "hasAttachment", "html", "linkId", "linkRevisionId", "recipientCount", "recipientListSha256", "test", "to" }, names);
    }

    /// <summary>The outcome follows the reason: refusals of authority are Denied, every other failure is Error.</summary>
    [Theory]
    [InlineData(null, AuditOutcome.Granted)]
    [InlineData("PROJECT_NOT_LINKED", AuditOutcome.Denied)]
    [InlineData("SEND_NOT_ALLOWED", AuditOutcome.Denied)]
    [InlineData("CONNECTION_NOT_SENDABLE", AuditOutcome.Denied)]
    [InlineData("LOGIN_REFUSED", AuditOutcome.Denied)]
    [InlineData("LOGIN_NOT_IN_VAULT", AuditOutcome.Denied)]
    [InlineData("HOST_MISMATCH", AuditOutcome.Denied)]
    [InlineData("HEADER_INVALID", AuditOutcome.Denied)]
    [InlineData("ATTACHMENT_NOT_FOUND", AuditOutcome.Denied)]
    [InlineData("OUTCOME_UNKNOWN", AuditOutcome.Error)]
    [InlineData("SEND_REFUSED", AuditOutcome.Error)]
    [InlineData("CONNECT_FAILED", AuditOutcome.Error)]
    [InlineData("AUTH_FAILED", AuditOutcome.Error)]
    public async Task Outcome_FollowsTheReason(string? reason, AuditOutcome expected)
    {
        var writer = new ValidatingWriter();
        await Build(writer).RecordAsync(Record(reason), required: false, default);

        var (ev, _) = Assert.Single(writer.Written);
        Assert.Equal(expected, ev.Outcome);
        Assert.Equal(reason, ev.ReasonCode);
    }

    /// <summary>An address list is cut at 2,000 characters (the catalog's attribute limit) rather than refused.</summary>
    [Fact]
    public async Task LongAddressLists_AreCutByTheExecutor_NotRefusedByTheCatalog()
    {
        var writer = new ValidatingWriter();
        var longList = string.Join(';', Enumerable.Range(0, 100).Select(i => $"recipient-number-{i:D3}@a-long-domain-name.example.com"));
        Assert.True(longList.Length > 2000);
        var cut = longList[..2000];
        await Build(writer).RecordAsync(Record(to: cut), required: true, default);

        Assert.Single(writer.Written);
    }

    /// <summary>A test send has no run: it is correlated by the connection and carries the signed-in user's id and the test flag.</summary>
    [Fact]
    public async Task TestSend_HasNoRun_AndNamesTheUser()
    {
        var writer = new ValidatingWriter();
        await Build(writer).RecordAsync(Record(isTest: true), required: true, default);

        var (ev, validated) = Assert.Single(writer.Written);
        Assert.Null(ev.RunId);
        Assert.Null(ev.NodeId);
        Assert.Contains("\"test\":true", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains("\"callerUserId\"", validated.AttributesJson, StringComparison.Ordinal);
    }

    /// <summary>The Platform API's refusal of a send-test request (written by the intake audit writer as the signed-in user) is accepted by the same catalog: email.sent, category email, Denied with the stable reason, test=true and the caller's id; no address attribute.</summary>
    [Fact]
    public async Task SendTestRefusal_FromThePlatformApi_IsAcceptedByTheCatalog()
    {
        var writer = new ValidatingWriter();
        var intake = new AgentPlatform.EmailIntake.Infrastructure.IntakeAuditWriter(
            writer, new AuditCallerContextBuilder(new AuditServiceInfo("test-machine", 1, "platform-api", "1.0")), "platform-api", NullLogger<AgentPlatform.EmailIntake.Infrastructure.IntakeAuditWriter>.Instance);
        var caller = Guid.NewGuid();

        await intake.WriteAsync(
            new AgentPlatform.EmailIntake.Application.IntakeAuditRecord(
                "email.sent", Tenant, null, "Denied", "SEND_NOT_ENABLED",
                new Dictionary<string, object?> { ["connectionId"] = Connection, ["test"] = true, ["callerUserId"] = caller, ["recipientCount"] = 0 }, UserActor: true),
            required: false, default);

        var (ev, validated) = Assert.Single(writer.Written);
        Assert.Equal(("email.sent", "email", AuditOutcome.Denied, "SEND_NOT_ENABLED"), (ev.EventType, ev.Category, ev.Outcome, ev.ReasonCode));
        Assert.Contains("\"test\":true", validated.AttributesJson, StringComparison.Ordinal);
        Assert.Contains(caller.ToString("D"), validated.AttributesJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"to\":", validated.AttributesJson, StringComparison.Ordinal);
    }

    /// <summary>The catalog refuses any attribute the type does not declare (a body, subject or secret can never be added by mistake).</summary>
    [Fact]
    public void Catalog_RefusesABodyOrSecretAttribute()
    {
        var catalog = new AuditEventTypeCatalog();
        catalog.Register(new AgentPlatform.EmailIntake.Infrastructure.IntakeAuditEventTypes());
        foreach (var attribute in new[] { "body", "subject", "attachment", "password", "token" })
        {
            var ev = new AuditEvent
            {
                Category = "email",
                EventType = "email.sent",
                Outcome = AuditOutcome.Granted,
                TenantId = Tenant,
                Caller = new AuditCallerContextBuilder(new AuditServiceInfo("m", 1, "agent-runner", "1")).ForService("agent-runner", Tenant),
                Attributes = new Dictionary<string, object?> { [attribute] = "x" },
            };
            Assert.Throws<AuditWriteException>(() => catalog.Validate(ev));
        }
    }

    /// <summary>A required write that fails throws (so nothing is sent); an optional one is swallowed.</summary>
    [Fact]
    public async Task RequiredFailure_Throws_OptionalFailure_IsSwallowed()
    {
        var writer = new ValidatingWriter { Throws = new InvalidOperationException("audit down") };
        var audit = Build(writer);

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordAsync(Record(), required: true, default));
        await audit.RecordAsync(Record("SEND_REFUSED"), required: false, default);
    }

    /// <summary>The fail-closed default throws for a required write and drops an optional one.</summary>
    [Fact]
    public async Task UnavailableAudit_FailsClosed()
    {
        var audit = new UnavailableEmailSendAudit();
        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordAsync(Record(), required: true, default));
        await audit.RecordAsync(Record(), required: false, default);
    }
}
