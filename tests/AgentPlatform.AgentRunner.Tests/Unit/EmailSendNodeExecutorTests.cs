// File: EmailSendNodeExecutorTests.cs
// Unit tests of the "email.send" executor (build-send-email-step) over in-memory doubles for its ports, with the REAL composer, sanitiser, binding resolver and options. They prove:
//   * the sent output (sent, messageId, recipientCount, the email as sent for the run page) and that the Granted audit record is REQUIRED, written before the send, with addresses and no body;
//   * every refusal fails the step with a plain message and a stable code, sends nothing and, for a refusal of authority, writes a Denied audit record: not linked, a link without the Send
//     permission ("This project is not allowed to send from <connection name>"), a connection not approved for sending, a refused login, a failed required audit write;
//   * the safety rules reach the step: CRLF in any header field or in a bound value, more than 100 addresses, an attachment over 10 MB or one that is not this run's file, HTML encoding of
//     bound values in an HTML body and the sanitised template;
//   * NO RETRY and NO DUPLICATE: a failed send is never repeated; a re-run of the same execution (same run, node and NodeVisitCount) returns the recorded result and does not send again, and a
//     claim with no recorded outcome fails "in doubt" without sending;
//   * the failure result always carries { sent: false, error } so a "Continue and record the error" step has outputs for later bindings.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.Audit.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>The executor over fakes.</summary>
public sealed class EmailSendNodeExecutorTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();
    private static readonly Guid ConnectionId = Guid.NewGuid();

    private sealed class Rig
    {
        public FakeSendConnections Connections { get; } = new();
        public ScriptedLinkGate Gate { get; } = new() { ConnectionName = "AP mailbox" };
        public FakeArtifactStore Artifacts { get; } = new();
        public InMemorySendStore Store { get; } = new();
        public ScriptedLogins Logins { get; } = new();
        public RecordingSender Sender { get; } = new();
        public RecordingEmailAudit Audit { get; } = new();
        public FakeAttribution Attribution { get; } = new() { ProjectId = Project };

        /// <summary>Creates the rig with its doubles.</summary>
        public Rig() =>
            Connections.Facts = new SendConnectionFacts(ConnectionId, "AP mailbox", Guid.NewGuid(), "Mailbox", "ap-mailbox", "smtp.corp.example", 587, "startTls", "ap-robot@corp.example");

        /// <summary>Builds the real executor over the rig's doubles.</summary>
        /// <returns>The executor.</returns>
        public EmailSendNodeExecutor Executor() =>
            new(Connections, Gate, new FakeLoginNames(), new RunArtifactScope(Artifacts, Attribution, null), Artifacts, Store, Logins, Sender, Audit, Attribution, NullLogger<EmailSendNodeExecutor>.Instance);
    }

    /// <summary>Builds a node context for a run with the given properties and visit count.</summary>
    /// <param name="runId">The run id.</param>
    /// <param name="properties">The properties.</param>
    /// <param name="visit">The visit.</param>
    /// <param name="nodeId">The node id.</param>
    /// <returns>The context.</returns>
    private static NodeContext Context(Guid runId, IReadOnlyDictionary<string, string>? properties = null, int visit = 1, string nodeId = "send") =>
        new(runId, Tenant, nodeId, EmailSendNodeExecutor.NodeType, properties ?? Props(), visit, null, null);

    /// <summary>Builds the properties of a valid send step with the given keys replaced.</summary>
    /// <param name="overrides">The overrides.</param>
    /// <returns>The properties.</returns>
    private static IReadOnlyDictionary<string, string> Props(params (string Key, string Value)[] overrides)
    {
        var props = new Dictionary<string, string>
        {
            ["ConnectionId"] = ConnectionId.ToString("D"),
            ["To"] = "ap-team@demo.local; requester@demo.local",
            ["Subject"] = "Invoice exceptions",
            ["Body"] = "Please review the attached report.",
        };
        foreach (var (key, value) in overrides)
        {
            props[key] = value;
        }

        return props;
    }

    /// <summary>Parses a JSON text.</summary>
    /// <param name="json">The json.</param>
    /// <returns>The root element.</returns>
    private static JsonElement Parse(string? json) => JsonDocument.Parse(json!).RootElement;

    /// <summary>A plain send: the output carries sent, messageId, recipientCount and the email as sent; the sender got the validated message and the approved SMTP target; the lease was revoked.</summary>
    [Fact]
    public async Task Send_Succeeds_WithTheEmailAsSent()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var result = await rig.Executor().ExecuteAsync(Context(runId, Props(("Cc", "boss@demo.local"), ("Bcc", "audit@demo.local"), ("ReplyTo", "reply@demo.local"))), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = Parse(result.OutputPayloadJson);
        Assert.True(output.GetProperty("sent").GetBoolean());
        Assert.Equal("msg-1@corp.example", output.GetProperty("messageId").GetString());
        Assert.Equal(4, output.GetProperty("recipientCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, output.GetProperty("error").ValueKind);
        var email = output.GetProperty("email");
        Assert.Equal("ap-robot@corp.example", email.GetProperty("from").GetString());
        Assert.Equal("Invoice exceptions", email.GetProperty("subject").GetString());
        Assert.Equal("plain", email.GetProperty("format").GetString());
        Assert.Equal("Please review the attached report.", email.GetProperty("body").GetString());
        Assert.Equal("AP mailbox login", email.GetProperty("login").GetString());
        Assert.Equal("audit@demo.local", email.GetProperty("bcc")[0].GetString());
        Assert.Equal(JsonValueKind.Null, email.GetProperty("attachment").ValueKind);
        Assert.DoesNotContain("marker-smtp-password", result.OutputPayloadJson, StringComparison.Ordinal);

        var (target, mail) = Assert.Single(rig.Sender.Sent);
        Assert.Equal(new SmtpTarget("smtp.corp.example", 587, "startTls"), target);
        Assert.Equal("ap-robot@corp.example", mail.From);
        Assert.Equal(4, mail.RecipientCount);
        Assert.Equal("send-user", rig.Logins.Requests.Single().ScopeName == "ap-mailbox" ? "send-user" : "wrong scope");
        Assert.Equal(1, rig.Logins.Disposed);
        Assert.Equal("email.send", rig.Gate.LastOperationKey);
        Assert.Equal("Sent", rig.Store.StatusOf(runId, "send", 1));
    }

    /// <summary>The Granted audit record is required, comes first, names the run, link and addresses, and never holds a body, subject or secret.</summary>
    [Fact]
    public async Task GrantedAudit_IsRequired_WithAddresses_AndNoBody()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        await rig.Executor().ExecuteAsync(Context(runId, Props(("Bcc", "audit@demo.local"))), CancellationToken.None);

        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.True(required);
        Assert.Null(record.ReasonCode);
        Assert.Equal(runId, record.RunId);
        Assert.Equal("send", record.NodeId);
        Assert.Equal(Project, record.ProjectId);
        Assert.Equal(ConnectionId, record.ConnectionId);
        Assert.Equal(rig.Logins.LinkId, record.LinkId);
        Assert.Equal(rig.Logins.LinkRevisionId, record.LinkRevisionId);
        Assert.Equal(3, record.RecipientCount);
        Assert.Equal("ap-team@demo.local;requester@demo.local", record.To);
        Assert.Equal("audit@demo.local", record.Bcc);
        Assert.Equal(AuditOutcome.Granted, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(record.ReasonCode));
        var text = JsonSerializer.Serialize(record);
        Assert.DoesNotContain("Please review", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Invoice exceptions", text, StringComparison.Ordinal);
        Assert.DoesNotContain("marker-smtp-password", text, StringComparison.Ordinal);
    }

    /// <summary>A failed required audit write sends nothing and fails the step.</summary>
    [Fact]
    public async Task AuditFailure_SendsNothing()
    {
        var rig = new Rig();
        rig.Audit.ThrowOnRequired = new InvalidOperationException("audit store down");
        var runId = Guid.NewGuid();
        var result = await rig.Executor().ExecuteAsync(Context(runId), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal(1, rig.Logins.Disposed);
        Assert.Equal("Failed", rig.Store.StatusOf(runId, "send", 1));
        Assert.Contains("AUDIT_UNAVAILABLE", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>Not linked and a link without the Send permission both fail with the plain sentence, ask for no login, send nothing and write a Denied record.</summary>
    [Theory]
    [InlineData(ProjectLinkGateResult.NotLinked, "PROJECT_NOT_LINKED")]
    [InlineData(ProjectLinkGateResult.SendNotAllowed, "SEND_NOT_ALLOWED")]
    [InlineData(ProjectLinkGateResult.OperationNotAllowed, "SEND_NOT_ALLOWED")]
    [InlineData(ProjectLinkGateResult.LoginInvalid, "LINK_LOGIN_INVALID")]
    public async Task LinkRefusals_AreDenied_WithThePlainSentence(ProjectLinkGateResult gate, string code)
    {
        var rig = new Rig();
        rig.Gate.Result = gate;
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Equal($"{code}: This project is not allowed to send from AP mailbox.", result.ErrorMessage);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal(0, rig.Store.Claims);
        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.False(required);
        Assert.Equal(code, record.ReasonCode);
        Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(record.ReasonCode));
        var output = Parse(result.OutputPayloadJson);
        Assert.False(output.GetProperty("sent").GetBoolean());
        Assert.Equal("This project is not allowed to send from AP mailbox.", output.GetProperty("error").GetString());
    }

    /// <summary>A connection that is not approved for sending is refused with its own code and a Denied record.</summary>
    [Fact]
    public async Task ConnectionNotApprovedForSending_IsDenied()
    {
        var rig = new Rig { };
        rig.Connections.Facts = null;
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Contains("CONNECTION_NOT_SENDABLE", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(Assert.Single(rig.Audit.Records).Record.ReasonCode));
    }

    /// <summary>A login the Broker refuses (no link at the Broker, no Send permission, not in the vault, wrong host) fails the step as CredentialFailure, records Failed, audits Denied and sends nothing.</summary>
    [Theory]
    [InlineData("PROJECT_NOT_LINKED")]
    [InlineData("SEND_NOT_ALLOWED")]
    [InlineData("CONNECTION_NOT_SENDABLE")]
    [InlineData("LOGIN_NOT_IN_VAULT")]
    [InlineData("LOGIN_REFUSED")]
    [InlineData("HOST_MISMATCH")]
    public async Task LoginRefusals_FailTheStep_AndAreAuditedDenied(string code)
    {
        var rig = new Rig();
        rig.Logins.RefuseWith = code;
        var runId = Guid.NewGuid();
        var result = await rig.Executor().ExecuteAsync(Context(runId), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.CredentialFailure, result.ErrorCategory);
        Assert.StartsWith(code + ":", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal("Failed", rig.Store.StatusOf(runId, "send", 1));
        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.False(required);
        Assert.Equal(code, record.ReasonCode);
        Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(code));
    }

    /// <summary>Bad options fail with Validation before anything is read.</summary>
    [Theory]
    [InlineData("ConnectionId", "")]
    [InlineData("ConnectionId", "not-a-guid")]
    [InlineData("To", "")]
    [InlineData("Subject", " ")]
    [InlineData("Format", "rtf")]
    public async Task BadOptions_AreValidationFailures(string key, string value)
    {
        var rig = new Rig();
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props((key, value))), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("EMAIL_OPTIONS_INVALID", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Gate.Calls);
        Assert.Equal(0, rig.Sender.Calls);
    }

    /// <summary>A line break in a header field (or in a value a binding brought in) refuses the step and sends nothing; the message never repeats the value.</summary>
    [Theory]
    [InlineData("To", "a@demo.local\r\nBcc: evil@evil.test")]
    [InlineData("Cc", "a@demo.local\nBcc: evil@evil.test")]
    [InlineData("Bcc", "a@demo.local\rx")]
    [InlineData("ReplyTo", "a@demo.local\r\nx: y")]
    [InlineData("Subject", "Hello\r\nBcc: evil@evil.test")]
    public async Task HeaderInjection_IsRefused(string key, string value)
    {
        var rig = new Rig();
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props((key, value))), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Contains("HEADER_INVALID", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", result.ErrorMessage + result.OutputPayloadJson, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal(0, rig.Logins.Requests.Count);
    }

    /// <summary>An address that is not one plain mailbox, and more than 100 addresses in total, are refused.</summary>
    [Fact]
    public async Task AddressRules_AndTheHundredBound()
    {
        var rig = new Rig();
        var bad = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props(("To", "Name <a@demo.local>"))), CancellationToken.None);
        Assert.Contains("ADDRESS_INVALID", bad.ErrorMessage, StringComparison.Ordinal);

        var many = string.Join(';', Enumerable.Range(0, 101).Select(i => $"u{i}@demo.local"));
        var tooMany = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props(("To", many))), CancellationToken.None);
        Assert.Contains("RECIPIENT_COUNT", tooMany.ErrorMessage, StringComparison.Ordinal);

        var hundred = string.Join(';', Enumerable.Range(0, 100).Select(i => $"u{i}@demo.local"));
        var ok = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props(("To", hundred))), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, ok.Status);
        Assert.Equal(1, rig.Sender.Calls);
    }

    /// <summary>F2: a bound value holding ';', ',' or a control character inserted into To, Cc, Bcc or ReplyTo fails the step with a plain message; the author's own literal ';' still works; a clean bound value works; other fields are untouched.</summary>
    [Theory]
    [InlineData("To", "x@demo.local;evil@evil.test")]
    [InlineData("Cc", "x@demo.local,evil@evil.test")]
    [InlineData("Bcc", "x@demo.local\r\nevil@evil.test")]
    [InlineData("ReplyTo", "x@demo.local\tevil")]
    public void BoundAddressValue_WithSeparatorOrControl_IsRefused(string key, string injected)
    {
        var scope = new BindingScope(JsonSerializer.Serialize(new { who = injected }), new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
        var properties = new Dictionary<string, string>(Props((key, "{{input.who}}")));
        Assert.False(NodeBindings.TryResolveForNode(EmailSendNodeExecutor.NodeType, properties, scope, out _, out _, out var error));
        Assert.Contains(key, error, StringComparison.Ordinal);
        Assert.Contains("one plain email address", error, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", error, StringComparison.Ordinal);

        var literal = new Dictionary<string, string>(Props((key, "a@demo.local; b@demo.local; {{input.ok}}")));
        var clean = new BindingScope("{\"ok\":\"c@demo.local\"}", new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
        Assert.True(NodeBindings.TryResolveForNode(EmailSendNodeExecutor.NodeType, literal, clean, out var resolved, out _, out error), error);
        Assert.Equal("a@demo.local; b@demo.local; c@demo.local", resolved[key]);

        var subject = new Dictionary<string, string>(Props(("Subject", "Report, {{input.who}}")));
        Assert.True(NodeBindings.TryResolveForNode(EmailSendNodeExecutor.NodeType, subject, new BindingScope("{\"who\":\"a;b,c\"}", new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null), out _, out _, out _));
    }

    /// <summary>An HTML body is sanitised (script and handlers gone) and a plain-text alternative exists; a bound value in the HTML body arrives encoded (the resolver the orchestrator uses).</summary>
    [Fact]
    public async Task Html_IsSanitised_AndBoundValuesAreEncoded()
    {
        var scope = new BindingScope(
            "{\"requester\":\"<script>alert(1)</script><b>Ann</b>\"}",
            new Dictionary<string, RetainedOutput>(), new Dictionary<string, AssetBindingValue>(), null);
        var properties = new Dictionary<string, string>(Props(
            ("Format", "html"),
            ("Body", "<p onclick=\"x()\">Hello {{input.requester}}</p><script>steal()</script><a href=\"javascript:alert(1)\">go</a>")));
        Assert.True(NodeBindings.TryResolveForNode(EmailSendNodeExecutor.NodeType, properties, scope, out var resolved, out _, out var error), error);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;&lt;b&gt;Ann&lt;/b&gt;", resolved["Body"], StringComparison.Ordinal);

        var rig = new Rig();
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), resolved), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var (_, mail) = Assert.Single(rig.Sender.Sent);
        Assert.NotNull(mail.HtmlBody);
        Assert.DoesNotContain("<script", mail.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("steal", mail.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("onclick", mail.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", mail.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Hello &lt;script&gt;", mail.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Hello", mail.TextBody, StringComparison.Ordinal);
        Assert.Equal("html", Parse(result.OutputPayloadJson).GetProperty("email").GetProperty("format").GetString());
    }

    /// <summary>A file of this run is attached with a derived display name; the output names its size.</summary>
    [Fact]
    public async Task Attachment_OfThisRun_IsSent()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var artifact = rig.Artifacts.Add(Tenant, Project, runId, System.Text.Encoding.UTF8.GetBytes("id,total\n1,2\n"), ArtifactContentTypes.Csv);
        var result = await rig.Executor().ExecuteAsync(Context(runId, Props(("Attachment", "artifact:" + artifact.ToString("D")))), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var (_, mail) = Assert.Single(rig.Sender.Sent);
        Assert.Equal("results.csv", mail.Attachment!.FileName);
        Assert.Equal("text/csv", mail.Attachment.ContentType);
        var attachment = Parse(result.OutputPayloadJson).GetProperty("email").GetProperty("attachment");
        Assert.Equal("results.csv", attachment.GetProperty("name").GetString());
        Assert.Equal(13, attachment.GetProperty("sizeBytes").GetInt64());
    }

    /// <summary>A file of ANOTHER run, another tenant or another project, a missing file and a value that is not an id are all the same ATTACHMENT_NOT_FOUND; nothing is sent.</summary>
    [Fact]
    public async Task Attachment_OutsideTheRun_IsRefused()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var others = new[]
        {
            rig.Artifacts.Add(Tenant, Project, Guid.NewGuid(), new byte[] { 1 }, ArtifactContentTypes.Csv),
            rig.Artifacts.Add(Guid.NewGuid(), Project, runId, new byte[] { 1 }, ArtifactContentTypes.Csv),
            rig.Artifacts.Add(Tenant, Guid.NewGuid(), runId, new byte[] { 1 }, ArtifactContentTypes.Csv),
        };
        foreach (var attachment in others.Select(id => id.ToString("D")).Append(Guid.NewGuid().ToString("D")).Append("../../etc/passwd").Append("C:\\secret.txt"))
        {
            var result = await rig.Executor().ExecuteAsync(Context(runId, Props(("Attachment", attachment))), CancellationToken.None);
            Assert.Equal(NodeExecutionStatus.Failed, result.Status);
            Assert.Contains("ATTACHMENT_NOT_FOUND", result.ErrorMessage, StringComparison.Ordinal);
        }

        Assert.Equal(0, rig.Sender.Calls);
    }

    /// <summary>An attachment over 10 MB is refused from the artifact row, before any byte is read.</summary>
    [Fact]
    public async Task Attachment_OverTenMegabytes_IsRefused_BeforeReading()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var artifact = rig.Artifacts.Add(Tenant, Project, runId, new byte[] { 1 }, ArtifactContentTypes.Csv, sizeBytes: (10L * 1024 * 1024) + 1);
        var result = await rig.Executor().ExecuteAsync(Context(runId, Props(("Attachment", artifact.ToString("D")))), CancellationToken.None);

        Assert.Contains("ATTACHMENT_TOO_LARGE", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Artifacts.PlaintextReads);
        Assert.Equal(0, rig.Sender.Calls);
    }

    /// <summary>F1: every compose refusal (a CRLF attempt, an invalid address, the subject) leaves a Denied email.sent record with the code as the reason; the record carries no count or address (the message was never composed) and never the injected text. A bad option (empty subject) is refused earlier and writes no record.</summary>
    [Theory]
    [InlineData("To", "a@demo.local\r\nBcc: evil@evil.test", "HEADER_INVALID")]
    [InlineData("Cc", "a@demo.local\nBcc: evil@evil.test", "HEADER_INVALID")]
    [InlineData("To", "Name <a@demo.local>", "ADDRESS_INVALID")]
    [InlineData("Subject", "Hello\r\nBcc: evil@evil.test", "HEADER_INVALID")]
    [InlineData("Subject", " ", "EMAIL_OPTIONS_INVALID")]
    public async Task ComposeRefusals_AreAuditedDenied(string key, string value, string code)
    {
        var rig = new Rig();
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props((key, value))), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(0, rig.Sender.Calls);
        if (code == "EMAIL_OPTIONS_INVALID")
        {
            Assert.Empty(rig.Audit.Records);
            return;
        }

        var (record, required) = Assert.Single(rig.Audit.Records);
        Assert.False(required);
        Assert.Equal(code, record.ReasonCode);
        Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(record.ReasonCode));
        Assert.Equal(0, record.RecipientCount);
        Assert.Null(record.To);
        Assert.Null(record.RecipientListSha256);
        Assert.DoesNotContain("evil", JsonSerializer.Serialize(record), StringComparison.Ordinal);
    }

    /// <summary>F1: the recipient bound is audited Denied too.</summary>
    [Fact]
    public async Task RecipientBound_IsAuditedDenied()
    {
        var rig = new Rig();
        var many = string.Join(';', Enumerable.Range(0, 101).Select(i => $"u{i}@demo.local"));
        await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props(("To", many))), CancellationToken.None);

        var (record, _) = Assert.Single(rig.Audit.Records);
        Assert.Equal("RECIPIENT_COUNT", record.ReasonCode);
        Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(record.ReasonCode));
    }

    /// <summary>F1: an attachment of another run (and one over 10 MB) leaves a Denied record with the code and the valid recipients' count; nothing is sent and no body or subject is recorded.</summary>
    [Fact]
    public async Task AttachmentRefusals_AreAuditedDenied()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var foreign = rig.Artifacts.Add(Tenant, Project, Guid.NewGuid(), new byte[] { 1 }, ArtifactContentTypes.Csv);
        var huge = rig.Artifacts.Add(Tenant, Project, runId, new byte[] { 1 }, ArtifactContentTypes.Csv, sizeBytes: (10L * 1024 * 1024) + 1);
        await rig.Executor().ExecuteAsync(Context(runId, Props(("Attachment", foreign.ToString("D")))), CancellationToken.None);
        await rig.Executor().ExecuteAsync(Context(runId, Props(("Attachment", huge.ToString("D")))), CancellationToken.None);

        Assert.Equal(0, rig.Sender.Calls);
        Assert.Equal(new string?[] { "ATTACHMENT_NOT_FOUND", "ATTACHMENT_TOO_LARGE" }, rig.Audit.Records.Select(r => r.Record.ReasonCode));
        foreach (var (record, required) in rig.Audit.Records)
        {
            Assert.False(required);
            Assert.Equal(AuditOutcome.Denied, AgentPlatform.AgentRunner.Infrastructure.ExternalServices.EmailSendAudit.OutcomeOf(record.ReasonCode));
            Assert.Equal(2, record.RecipientCount);
            Assert.False(record.HasAttachment);
            Assert.DoesNotContain("Please review", JsonSerializer.Serialize(record), StringComparison.Ordinal);
        }
    }

    /// <summary>F4: with 100 long addresses the audit lists are cut on an address boundary within 2,000 characters, the full count (100) and a SHA-256 of the full list are recorded.</summary>
    [Fact]
    public async Task AuditLists_AreCutOnAnAddressBoundary_WithCountAndHash()
    {
        var rig = new Rig();
        var addresses = Enumerable.Range(0, 100).Select(i => $"recipient-number-{i:D3}@a-long-domain-name.example.com").ToArray();
        Assert.True(string.Join(';', addresses).Length > 2000);
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid(), Props(("To", string.Join(';', addresses)))), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);

        var (record, _) = Assert.Single(rig.Audit.Records);
        Assert.Equal(100, record.RecipientCount);
        Assert.True(record.To!.Length <= 2000);
        var kept = record.To.Split(';');
        Assert.All(kept, a => Assert.Contains(a, addresses));
        Assert.True(kept.Length < 100);
        Assert.Equal(addresses.Take(kept.Length), kept);
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join(';', addresses) + "\n\n"))).ToLowerInvariant();
        Assert.Equal(expected, record.RecipientListSha256);
    }

    /// <summary>F6: a send whose outcome is unknown fails with OUTCOME_UNKNOWN and its plain sentence, is recorded Failed, is never retried, and a re-run of the same execution returns the same sentence without sending.</summary>
    [Fact]
    public async Task OutcomeUnknown_IsDistinct_AndNeverRetried()
    {
        var rig = new Rig();
        rig.Sender.FailWith = MailSendErrorCodes.OutcomeUnknown;
        var runId = Guid.NewGuid();
        var first = await rig.Executor().ExecuteAsync(Context(runId), CancellationToken.None);

        const string sentence = "The mail server did not confirm delivery; the email may or may not have been sent. It was not retried.";
        Assert.Equal(NodeErrorCategory.ToolFailure, first.ErrorCategory);
        Assert.Equal("OUTCOME_UNKNOWN: " + sentence, first.ErrorMessage);
        Assert.Equal(sentence, Parse(first.OutputPayloadJson).GetProperty("error").GetString());
        Assert.Equal("Failed", rig.Store.StatusOf(runId, "send", 1));
        Assert.Equal("OUTCOME_UNKNOWN", rig.Audit.Records.Last().Record.ReasonCode);

        var second = await rig.Executor().ExecuteAsync(Context(runId), CancellationToken.None);
        Assert.Equal(1, rig.Sender.Calls);
        Assert.Equal("OUTCOME_UNKNOWN: " + sentence, second.ErrorMessage);
    }

    /// <summary>A server refusal fails the step (ToolFailure) with the fixed sentence, records Failed, writes an Error audit record after the Granted one, revokes the lease and does NOT retry.</summary>
    [Fact]
    public async Task FailedSend_IsNotRetried_AndIsAudited()
    {
        var rig = new Rig();
        rig.Sender.FailWith = MailSendErrorCodes.Refused;
        var runId = Guid.NewGuid();
        var context = Context(runId);
        var first = await rig.Executor().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, first.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, first.ErrorCategory);
        Assert.Equal("SEND_REFUSED: The mail server refused the message.", first.ErrorMessage);
        var output = Parse(first.OutputPayloadJson);
        Assert.False(output.GetProperty("sent").GetBoolean());
        Assert.Equal("The mail server refused the message.", output.GetProperty("error").GetString());
        Assert.Equal(1, rig.Sender.Calls);
        Assert.Equal(1, rig.Logins.Disposed);
        Assert.Equal("Failed", rig.Store.StatusOf(runId, "send", 1));
        Assert.Equal(new[] { true, false }, rig.Audit.Records.Select(r => r.Required));
        Assert.Equal(new string?[] { null, "SEND_REFUSED" }, rig.Audit.Records.Select(r => r.Record.ReasonCode));

        // The same execution again (a crash re-run, a duplicate delivery): the recorded failure, no new connection, no new login.
        rig.Sender.FailWith = null;
        var second = await rig.Executor().ExecuteAsync(context, CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Failed, second.Status);
        Assert.Equal(1, rig.Sender.Calls);
        Assert.Single(rig.Logins.Requests);
    }

    /// <summary>A re-run of an execution that was SENT returns the recorded result and sends nothing again; the next visit of the same node (a loop iteration) sends its own message.</summary>
    [Fact]
    public async Task ReRun_AfterARecordedSend_DoesNotSendAgain()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        var context = Context(runId);
        var first = await rig.Executor().ExecuteAsync(context, CancellationToken.None);
        var again = await rig.Executor().ExecuteAsync(context, CancellationToken.None);
        var thrice = await rig.Executor().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(1, rig.Sender.Calls);
        Assert.Equal(first.OutputPayloadJson, again.OutputPayloadJson);
        Assert.Equal(first.OutputPayloadJson, thrice.OutputPayloadJson);
        Assert.Single(rig.Logins.Requests);

        var nextIteration = await rig.Executor().ExecuteAsync(Context(runId, visit: 2), CancellationToken.None);
        Assert.Equal(NodeExecutionStatus.Succeeded, nextIteration.Status);
        Assert.Equal(2, rig.Sender.Calls);
        Assert.Equal("msg-2@corp.example", Parse(nextIteration.OutputPayloadJson).GetProperty("messageId").GetString());
    }

    /// <summary>A claim with no recorded outcome (an earlier attempt may have reached the server) fails "in doubt" and sends nothing.</summary>
    [Fact]
    public async Task ClaimInDoubt_FailsWithoutSending()
    {
        var rig = new Rig();
        var runId = Guid.NewGuid();
        rig.Store.Seed(runId, "send", 1, "Sending");
        var result = await rig.Executor().ExecuteAsync(Context(runId), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Contains("SEND_ALREADY_ATTEMPTED", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Empty(rig.Logins.Requests);
    }

    /// <summary>A send record that cannot be written sends nothing.</summary>
    [Fact]
    public async Task ClaimFailure_SendsNothing()
    {
        var rig = new Rig();
        rig.Store.ClaimThrows = new InvalidOperationException("db down");
        var result = await rig.Executor().ExecuteAsync(Context(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Contains("SEND_RECORD_UNAVAILABLE", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Sender.Calls);
        Assert.Empty(rig.Logins.Requests);
    }

    /// <summary>The descriptor offers no retry keys and the orchestrator never gives the node a retry policy.</summary>
    [Fact]
    public void NoRetry_InTheDescriptor()
    {
        var descriptor = AgentPlatform.AgentRunner.Application.NodeTypes.NodeTypeDescriptorCatalog.Find("email.send")!;
        Assert.False(descriptor.Behaviour.RetrySupported);
        Assert.Contains(descriptor.Properties, p => p.Name == AgentPlatform.AgentRunner.Application.NodeTypes.NodeTypeDescriptorCatalog.ContinueOnFailureKey);
        Assert.DoesNotContain(descriptor.Properties, p => p.Name is "MaxAttempts" or "BackoffSeconds" or "TimeoutSeconds");
    }
}
