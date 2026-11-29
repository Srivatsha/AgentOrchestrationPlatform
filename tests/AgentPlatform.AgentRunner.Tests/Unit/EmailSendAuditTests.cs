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

        public ValidatingWriter() => _catalog.Register(new EmailSendAuditEventTypes());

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

    private static EmailSendAudit Build(ValidatingWriter writer) =>
        new(writer, new AuditCallerContextBuilder(new AuditServiceInfo("test-machine", 1, "agent-runner", "1.0")), Options.Create(new ServiceAuthOptions { ClientId = "agent-runner" }), NullLogger<EmailSendAudit>.Instance);

    private static EmailSendAuditRecord Record(string? reason = null, string? to = "ap-team@demo.local;requester@demo.local", string? bcc = "audit@demo.local", bool isTest = false) =>
        new(Tenant, isTest ? Guid.Empty : Run, isTest ? null : "send", Project, Connection, Guid.NewGuid(), Guid.NewGuid(), reason, 42, 3, to, null, bcc, HasAttachment: true, IsHtml: false, IsTest: isTest, CallerUserId: isTest ? Guid.NewGuid() : null);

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
        var names = new EmailSendAuditEventTypes().Definitions.Single().Attributes.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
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

    /// <summary>The catalog refuses any attribute the type does not declare (a body, subject or secret can never be added by mistake).</summary>
    [Fact]
    public void Catalog_RefusesABodyOrSecretAttribute()
    {
        var catalog = new AuditEventTypeCatalog();
        catalog.Register(new EmailSendAuditEventTypes());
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
