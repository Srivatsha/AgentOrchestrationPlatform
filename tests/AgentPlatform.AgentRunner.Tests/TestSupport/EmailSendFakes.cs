// File: EmailSendFakes.cs
// In-memory doubles for the "Send email" step tests (build-send-email-step): the connection reader, the send-once record (with the same claim semantics as the SQL store), the SMTP login source,
// a recording IMailSender, a recording audit and a tiny link login reader. The REAL pieces they stand in for have their own tests: SqlEmailSendStore (EmailSendStoreTests, real database),
// BrokerSmtpLoginSource (BrokerSmtpLoginSourceTests), the real SMTP adapter (the EmailIntake test project's SmtpMailSenderTests and EmailSendDtfTests here), and the Broker's policy and link classes
// (the CredentialBroker test project).

using System.Collections.Concurrent;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>A connection reader with a fixed answer.</summary>
public sealed class FakeSendConnections : IMailSendConnectionReader
{
    /// <summary>The facts to answer; null means "not approved for sending".</summary>
    public SendConnectionFacts? Facts { get; set; }

    /// <summary>Thrown when set.</summary>
    public Exception? Throws { get; set; }

    /// <inheritdoc/>
    public Task<SendConnectionFacts?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        Throws is not null ? throw Throws : Task.FromResult(Facts is not null && Facts.ConnectionId == connectionId ? Facts : null);
}

/// <summary>An in-memory send-once record with the SQL store's semantics.</summary>
public sealed class InMemorySendStore : IEmailSendStore
{
    private readonly ConcurrentDictionary<(Guid Run, string Node, int Visit), (string Status, string? Result, string? Code)> _rows = new();

    /// <summary>Thrown by ClaimAsync when set.</summary>
    public Exception? ClaimThrows { get; set; }

    /// <summary>How many claims were made.</summary>
    public int Claims { get; private set; }

    /// <summary>The recorded status of an execution, or null.</summary>
    public string? StatusOf(Guid runId, string nodeId, int visit) => _rows.TryGetValue((runId, nodeId, visit), out var row) ? row.Status : null;

    /// <summary>Adds a row in a given state, as an earlier attempt would have left it.</summary>
    public void Seed(Guid runId, string nodeId, int visit, string status, string? resultJson = null, string? errorCode = null) => _rows[(runId, nodeId, visit)] = (status, resultJson, errorCode);

    /// <inheritdoc/>
    public Task<EmailSendClaimResult> ClaimAsync(Guid tenantId, Guid runId, string nodeId, int visitCount, Guid connectionId, CancellationToken cancellationToken)
    {
        Claims++;
        if (ClaimThrows is not null)
        {
            throw ClaimThrows;
        }

        var key = (runId, nodeId, visitCount);
        if (_rows.TryAdd(key, ("Sending", null, null)))
        {
            return Task.FromResult(new EmailSendClaimResult(EmailSendClaim.Claimed));
        }

        var row = _rows[key];
        return Task.FromResult(row.Status switch
        {
            "Sent" => new EmailSendClaimResult(EmailSendClaim.AlreadySent, row.Result),
            "Failed" => new EmailSendClaimResult(EmailSendClaim.AlreadyFailed, ErrorCode: row.Code),
            _ => new EmailSendClaimResult(EmailSendClaim.InDoubt),
        });
    }

    /// <inheritdoc/>
    public Task CompleteSentAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string messageId, int recipientCount, string resultJson, CancellationToken cancellationToken)
    {
        _rows[(runId, nodeId, visitCount)] = ("Sent", resultJson, null);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CompleteFailedAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string errorCode, CancellationToken cancellationToken)
    {
        _rows[(runId, nodeId, visitCount)] = ("Failed", null, errorCode);
        return Task.CompletedTask;
    }
}

/// <summary>A login source with a scripted answer; it records the requests.</summary>
public sealed class ScriptedLogins : ISmtpLoginSource
{
    /// <summary>The refusal code to answer (null: lease the fake server's login).</summary>
    public string? RefuseWith { get; set; }

    /// <summary>The link the lease names.</summary>
    public Guid LinkId { get; } = Guid.NewGuid();

    /// <summary>The link revision the lease names.</summary>
    public Guid LinkRevisionId { get; } = Guid.NewGuid();

    /// <summary>The requests so far.</summary>
    public List<SmtpLoginRequest> Requests { get; } = new();

    /// <summary>How many leases were disposed (revoked).</summary>
    public int Disposed { get; private set; }

    /// <summary>The username to lease.</summary>
    public string User { get; set; } = "send-user";

    /// <summary>The password to lease.</summary>
    public string Password { get; set; } = "marker-smtp-password-123";

    /// <inheritdoc/>
    public Task<SmtpLoginResult> AcquireAsync(SmtpLoginRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (RefuseWith is not null)
        {
            return Task.FromResult(new SmtpLoginResult(null, RefuseWith, LinkId, LinkRevisionId));
        }

        var credential = new MailboxCredential(new Dictionary<string, string> { ["username"] = User, ["password"] = Password });
        return Task.FromResult(new SmtpLoginResult(new FakeLease(this, credential), null));
    }

    private sealed class FakeLease : ISmtpLoginLease
    {
        private readonly ScriptedLogins _owner;

        /// <summary>Creates the lease.</summary>
        /// <param name="owner">The owner.</param>
        /// <param name="credential">The credential.</param>
        public FakeLease(ScriptedLogins owner, MailboxCredential credential)
        {
            _owner = owner;
            Credential = credential;
        }

        public MailboxCredential Credential { get; }

        public Guid? LinkId => _owner.LinkId;

        public Guid? LinkRevisionId => _owner.LinkRevisionId;

        /// <summary>Counts the disposal on the owner and clears the credential.</summary>
        public ValueTask DisposeAsync()
        {
            _owner.Disposed++;
            Credential.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>A sender that records every message and can fail with a chosen code.</summary>
public sealed class RecordingSender : IMailSender
{
    /// <summary>The messages "sent".</summary>
    public ConcurrentQueue<(SmtpTarget Target, OutgoingMail Mail)> Sent { get; } = new();

    /// <summary>The code to fail with (null: succeed).</summary>
    public string? FailWith { get; set; }

    /// <summary>How many times SendAsync was called (failures included).</summary>
    public int Calls { get; private set; }

    /// <inheritdoc/>
    public Task<MailSendResult> SendAsync(SmtpTarget target, MailboxCredential credential, OutgoingMail mail, CancellationToken cancellationToken)
    {
        Calls++;
        if (FailWith is not null)
        {
            throw new MailboxException(FailWith);
        }

        Sent.Enqueue((target, mail));
        return Task.FromResult(new MailSendResult("msg-" + Calls + "@corp.example", new DateTimeOffset(2026, 11, 29, 8, 0, 0, TimeSpan.Zero)));
    }
}

/// <summary>An email audit that records every call and can fail required writes.</summary>
public sealed class RecordingEmailAudit : IEmailSendAudit
{
    private readonly ConcurrentQueue<(EmailSendAuditRecord Record, bool Required)> _records = new();

    /// <summary>Thrown for a required write when set.</summary>
    public Exception? ThrowOnRequired { get; set; }

    /// <summary>Every call so far.</summary>
    public IReadOnlyList<(EmailSendAuditRecord Record, bool Required)> Records => _records.ToArray();

    /// <inheritdoc/>
    public Task RecordAsync(EmailSendAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        if (required && ThrowOnRequired is not null)
        {
            throw ThrowOnRequired;
        }

        _records.Enqueue((record, required));
        return Task.CompletedTask;
    }
}

/// <summary>A link login reader with a fixed answer.</summary>
public sealed class FakeLoginNames : ILinkLoginReader
{
    /// <inheritdoc/>
    public Task<LinkLoginFacts?> FindAsync(Guid tenantId, Guid runId, Guid connectionId, CancellationToken cancellationToken) =>
        Task.FromResult<LinkLoginFacts?>(new LinkLoginFacts("AP mailbox login", "Mailbox", "ap-mailbox"));
}
