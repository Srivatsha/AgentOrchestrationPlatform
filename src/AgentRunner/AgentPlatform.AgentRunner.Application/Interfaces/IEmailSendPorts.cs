// File: IEmailSendPorts.cs
// The Runner's ports for the "Send email" step (build-send-email-step; node type email.send). The executor is I/O only and sits in Infrastructure; these seams keep the SQL and the audit
// replaceable in tests without changing the rules:
//   * IMailSendConnectionReader reads, fresh on every call and in the run's own tenant, the ACTIVE revision of the named mailbox connection: its credential pair and its approved SMTP details
//     (server, port, security, Send as). A connection that is missing, archived, not Active or not approved for sending is null.
//   * IEmailSendStore is the send-once record keyed by (RunId, NodeId, NodeVisitCount): the row is CLAIMED before anything is sent. A second attempt for the same execution (a crash re-run, a
//     replay, a duplicated activity) finds the row and gets the recorded outcome (Sent, Failed) or "in doubt" (Sending: the earlier attempt may or may not have reached the server). It NEVER sends
//     again: decision 4 of the brief, no duplicates, ever.
//   * IEmailSendAudit records email.sent (granted and denied alike) in the platform audit. Never a body, attachment content, secret, token, vault path or key id.
// Nothing here holds a login or a password.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The approved send facts of a mailbox connection's Active revision.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="Name">The connection's name (for plain messages).</param>
/// <param name="RevisionId">The Active revision (the credential host decision is made on it).</param>
/// <param name="TargetType">The revision's credential target type (Mailbox).</param>
/// <param name="ScopeName">The revision's credential scope name (the pair the Broker matches; the link's own login is issued instead).</param>
/// <param name="SmtpServer">The approved SMTP server.</param>
/// <param name="SmtpPort">The approved SMTP port.</param>
/// <param name="SmtpSecurity">startTls, implicitTls or none.</param>
/// <param name="SendAs">The approved From address.</param>
public sealed record SendConnectionFacts(Guid ConnectionId, string Name, Guid RevisionId, string TargetType, string ScopeName, string SmtpServer, int SmtpPort, string SmtpSecurity, string SendAs);

/// <summary>Reads the approved send facts of a mailbox connection.</summary>
public interface IMailSendConnectionReader
{
    /// <summary>Reads the connection's Active revision for sending, fresh.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="connectionId">The connection the step names.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts, or null when the connection is unknown to the tenant, archived, has no Active revision or is not approved for sending. A read failure throws (the step fails Transient).</returns>
    Task<SendConnectionFacts?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);
}

/// <summary>The outcome of claiming the send of one step execution.</summary>
public enum EmailSendClaim
{
    /// <summary>This caller owns the send and may go on.</summary>
    Claimed = 0,

    /// <summary>An earlier attempt sent the message: return the recorded result, send nothing.</summary>
    AlreadySent = 1,

    /// <summary>An earlier attempt failed: return the recorded failure, send nothing (a failed send is never retried).</summary>
    AlreadyFailed = 2,

    /// <summary>An earlier attempt claimed the send and never recorded an outcome: it may have reached the server. Fail the step; send nothing.</summary>
    InDoubt = 3,
}

/// <summary>The claim's answer.</summary>
/// <param name="Outcome">What the caller must do.</param>
/// <param name="ResultJson">For AlreadySent: the recorded step output, exactly as returned the first time.</param>
/// <param name="ErrorCode">For AlreadyFailed: the recorded failure code.</param>
public sealed record EmailSendClaimResult(EmailSendClaim Outcome, string? ResultJson = null, string? ErrorCode = null);

/// <summary>The send-once record.</summary>
public interface IEmailSendStore
{
    /// <summary>Claims the send of one step execution.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="visitCount">NodeVisitCount: unique and deterministic per execution of the node (it also separates For Each iterations).</param>
    /// <param name="connectionId">The connection the message goes through.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Claimed for the first caller; otherwise what the earlier attempt left. A store failure throws: the step then fails and nothing is sent.</returns>
    Task<EmailSendClaimResult> ClaimAsync(Guid tenantId, Guid runId, string nodeId, int visitCount, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Records that the message was sent.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="visitCount">NodeVisitCount.</param>
    /// <param name="linkId">The link that allowed the send, or null.</param>
    /// <param name="linkRevisionId">The link revision, or null.</param>
    /// <param name="messageId">The Message-Id.</param>
    /// <param name="recipientCount">Recipients in To, Cc and Bcc.</param>
    /// <param name="resultJson">The step output exactly as it will be returned.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task CompleteSentAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string messageId, int recipientCount, string resultJson, CancellationToken cancellationToken);

    /// <summary>Records that the send failed (nothing was delivered, or the server refused it).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <param name="visitCount">NodeVisitCount.</param>
    /// <param name="linkId">The link, or null.</param>
    /// <param name="linkRevisionId">The link revision, or null.</param>
    /// <param name="errorCode">The stable failure code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task CompleteFailedAsync(Guid runId, string nodeId, int visitCount, Guid? linkId, Guid? linkRevisionId, string errorCode, CancellationToken cancellationToken);
}

/// <summary>The facts of one send for the audit record. Never a body, attachment content, secret, token, vault path or key id.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The node (null for a connection test send, which has no run).</param>
/// <param name="ProjectId">The run's project, or null.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="LinkId">The project link whose login was issued, or null (denied before a link was found).</param>
/// <param name="LinkRevisionId">The link revision, or null.</param>
/// <param name="ReasonCode">Null when sent; otherwise the stable code (SEND_NOT_ALLOWED, PROJECT_NOT_LINKED, LOGIN_REFUSED, SERVER_REFUSED ...).</param>
/// <param name="DurationMs">Elapsed milliseconds.</param>
/// <param name="RecipientCount">Recipients in To, Cc and Bcc (0 when the message was never composed).</param>
/// <param name="To">The To addresses ("a@x;b@y"), cut on an address boundary at 2,000 characters; null when none.</param>
/// <param name="Cc">The Cc addresses, cut on an address boundary at 2,000 characters; null when none.</param>
/// <param name="Bcc">The Bcc addresses, cut on an address boundary at 2,000 characters; null when none.</param>
/// <param name="HasAttachment">True when a file was attached.</param>
/// <param name="IsHtml">True for an HTML message.</param>
/// <param name="IsTest">True for the connection page's "send a test email to me".</param>
/// <param name="CallerUserId">For a test send: the signed-in user it was sent for; null for a run.</param>
/// <param name="RecipientListSha256">SHA-256 (lower-case hex) of the FULL To, Cc and Bcc lists, so a list cut for storage can still be proven; null when the message was not composed.</param>
public sealed record EmailSendAuditRecord(
    Guid TenantId, Guid RunId, string? NodeId, Guid? ProjectId, Guid ConnectionId, Guid? LinkId, Guid? LinkRevisionId, string? ReasonCode, int DurationMs, int RecipientCount,
    string? To = null, string? Cc = null, string? Bcc = null, bool HasAttachment = false, bool IsHtml = false, bool IsTest = false, Guid? CallerUserId = null, string? RecipientListSha256 = null);

/// <summary>Records sends in the platform audit.</summary>
public interface IEmailSendAudit
{
    /// <summary>Records one send attempt.</summary>
    /// <param name="record">The facts.</param>
    /// <param name="required">True: a failed write throws, so the caller can withhold the send. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is written.</returns>
    Task RecordAsync(EmailSendAuditRecord record, bool required, CancellationToken cancellationToken);
}
