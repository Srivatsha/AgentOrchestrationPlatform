// File: EmailSendNodeExecutor.cs
// The "email.send" node type ("Send email", build-send-email-step; owner decisions of 2026-11-29): sends ONE email, plain or HTML, with an optional file of the run attached, through an approved
// SMTP mailbox connection the run's project is linked to, using the LINK'S login. It runs entirely inside the node activity (I/O only in activities); the orchestrator only resolves the bindable
// properties (an HTML Body has each inserted value HTML-encoded) and schedules the activity, so the walk stays deterministic and replay-safe. A new node type: no existing orchestration step changed.
//
// FLOW (every refusal is a stable code with a plain message that never repeats an address, a subject or a body):
//   1. options (ConnectionId, To, Subject ...): a bad option is a Validation failure, nothing is read or sent;
//   2. the early link gate (IProjectConnectionLinkGate with the operation key email.send): no approved link, or a link without the Send permission, fails with
//      "This project is not allowed to send from <connection name>" and requests no lease; the connection must be Active and approved for sending (CONNECTION_NOT_SENDABLE);
//   3. the attachment (optional): the ONE run scoping rule (RunArtifactScope), at most 10 MB, read from the artifact store; any unreachable file is ATTACHMENT_NOT_FOUND;
//   4. the message is composed and validated (OutgoingMailComposer: addresses, headers, 1 to 100 recipients, subject, sanitised HTML with a plain-text alternative);
//   5. the send is CLAIMED in execution.EmailSends keyed by (run, node, NodeVisitCount) BEFORE anything else happens: a re-run of the activity (crash recovery, replay, duplicate) finds the row and
//      returns the recorded outcome (or fails "in doubt" when the earlier attempt never recorded one). It never sends twice;
//   6. the Broker issues the project link's login for THIS ONE send, bound to the approved SMTP destination (BrokerSmtpLoginSource); the Granted audit record email.sent is written BEFORE the
//      connection is opened (a failed write sends nothing);
//   7. ONE send attempt through IMailSender (the MailKit adapter, certificate validation on, bounded timeouts). The lease is revoked afterwards on every path.
// REFUSALS ARE AUDITED (security review F1): a compose or attachment refusal (HEADER_INVALID, ADDRESS_INVALID, RECIPIENT_COUNT, SUBJECT_INVALID, BODY_INVALID, ATTACHMENT_NOT_FOUND,
// ATTACHMENT_TOO_LARGE) writes a Denied email.sent record with the code as the reason. It never carries the body or any address that failed validation (a refused list could hold injected
// content); the recipient count and the valid addresses are present only when the message could be composed without the refused part.
// AUDIT LISTS (F4): each address list is cut on an address boundary (never mid-address) at 2,000 characters; the record also carries the FULL recipient count and a SHA-256 of the full list.
// A TIMEOUT OR IO ERROR AFTER THE SEND BEGAN (F6) is OUTCOME_UNKNOWN ("may or may not have been sent"); it is recorded as a failed, non-retryable send like any other.
// There is no retry here, no retry policy on the node (NoPolicyNodeTypes) and no DTF activity retry: a failed send fails the step (a System failure, never Business) unless the author chose
// "Continue and record the error" (ContinueOnFailure), in which case the failure result still carries { sent: false, error } for later bindings.
//
// NODE OUTPUT: { sent, messageId, recipientCount, error, errorCode, email: { from, to, cc, bcc, replyTo, subject, format, body, bodyTruncated, attachment: { name, sizeBytes }, sentAt, login } }.
// The email block is what the run page shows ("the email as sent"); the body is the text or the SANITISED html, shown escaped. It never holds a login, password, token, vault path or key id.
// LOGS (NLog behind ILogger): run id, node id, connection id, recipient count and codes only; never an address, subject, body or secret.

namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

/// <summary>Executor for an <c>"email.send"</c> node: one email through an approved SMTP mailbox connection, with the project link's login.</summary>
public sealed class EmailSendNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "email.send";

    /// <summary>Code: the node's options are not valid.</summary>
    public const string OptionsInvalidCode = "EMAIL_OPTIONS_INVALID";

    /// <summary>Code: the audit record could not be written, so nothing was sent.</summary>
    public const string AuditUnavailableCode = "AUDIT_UNAVAILABLE";

    /// <summary>The most characters of the body kept in the step output (the full text was sent).</summary>
    public const int MaxOutputBodyChars = 64 * 1024;

    private readonly IMailSendConnectionReader _connections;
    private readonly IProjectConnectionLinkGate _gate;
    private readonly ILinkLoginReader? _loginNames;
    private readonly RunArtifactScope _scope;
    private readonly IArtifactContentReader _artifacts;
    private readonly IEmailSendStore _store;
    private readonly ISmtpLoginSource _logins;
    private readonly IMailSender _sender;
    private readonly IEmailSendAudit _audit;
    private readonly IRunAttributionReader _runs;
    private readonly ILogger<EmailSendNodeExecutor> _logger;

    /// <summary>Creates the executor.</summary>
    /// <param name="connections">Reads the connection's approved send facts.</param>
    /// <param name="gate">The early project link gate.</param>
    /// <param name="loginNames">Reads the link's login name for the run page (null: not shown).</param>
    /// <param name="scope">The shared artifact scoping rule.</param>
    /// <param name="artifacts">Reads and decrypts the artifact.</param>
    /// <param name="store">The send-once record.</param>
    /// <param name="logins">Leases the link's SMTP login from the Broker.</param>
    /// <param name="sender">The SMTP sender (the MailKit adapter).</param>
    /// <param name="audit">The email.sent audit.</param>
    /// <param name="runs">Reads the run's project.</param>
    /// <param name="logger">Logger (ids, counts and codes only).</param>
    public EmailSendNodeExecutor(
        IMailSendConnectionReader connections, IProjectConnectionLinkGate gate, ILinkLoginReader? loginNames, RunArtifactScope scope, IArtifactContentReader artifacts, IEmailSendStore store,
        ISmtpLoginSource logins, IMailSender sender, IEmailSendAudit audit, IRunAttributionReader runs, ILogger<EmailSendNodeExecutor> logger)
    {
        _connections = connections;
        _gate = gate;
        _loginNames = loginNames;
        _scope = scope;
        _artifacts = artifacts;
        _store = store;
        _logins = logins;
        _sender = sender;
        _audit = audit;
        _runs = runs;
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>Sends the email for this node.</summary>
    /// <param name="context">The node's context; its TenantId, RunId, NodeId and NodeVisitCount are the only identities used.</param>
    /// <param name="cancellationToken">Cancellation of the caller (the activity passes None).</param>
    /// <returns>The node result: the sent email's output, or a coded failure that still carries { sent: false, error }.</returns>
    /// <remarks>Steps: see the file header, 1 to 7. Every failure after the claim records Failed in the send-once record (best effort) and never retries.</remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var options = EmailSendNodeOptions.FromProperties(context.Properties);
        if (options.Errors.Count > 0 || options.ConnectionId is not { } connectionId)
        {
            return Fail(context, NodeErrorCategory.Validation, OptionsInvalidCode, string.Join(" ", options.Errors));
        }

        Guid? projectId;
        try
        {
            projectId = (await _runs.GetAsync(context.TenantId, context.RunId, cancellationToken).ConfigureAwait(false)).ProjectId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: email.send could not read the run ({FailureType}).", context.NodeId, ex.GetType().Name);
            return Fail(context, NodeErrorCategory.Transient, "RUN_UNAVAILABLE", "The run could not be read, so the email was not sent.");
        }

        // 2. The early link gate (the Broker remains the authority for which login is issued).
        var decision = await _gate.CheckAsync(context.TenantId, context.RunId, connectionId, MailboxOperationKeys.Send, cancellationToken).ConfigureAwait(false);
        if (!decision.IsAllowed)
        {
            var code = decision.Result switch
            {
                ProjectLinkGateResult.NotLinked => "PROJECT_NOT_LINKED",
                ProjectLinkGateResult.LoginInvalid => "LINK_LOGIN_INVALID",
                _ => "SEND_NOT_ALLOWED",
            };
            await AuditAsync(context, projectId, connectionId, null, null, code, clock, null, options, null, cancellationToken).ConfigureAwait(false);
            var name = string.IsNullOrWhiteSpace(decision.ConnectionName) ? "this connection" : decision.ConnectionName;
            return Fail(context, NodeErrorCategory.Validation, code, $"This project is not allowed to send from {name}.");
        }

        SendConnectionFacts? facts;
        try
        {
            facts = await _connections.FindAsync(context.TenantId, connectionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: email.send could not read connection {ConnectionId} ({FailureType}).", context.NodeId, connectionId, ex.GetType().Name);
            return Fail(context, NodeErrorCategory.Transient, "CONNECTION_UNAVAILABLE", "The mailbox connection could not be read, so the email was not sent.");
        }

        if (facts is null)
        {
            await AuditAsync(context, projectId, connectionId, null, null, OutgoingMailCodes.ConnectionNotSendable, clock, null, options, null, cancellationToken).ConfigureAwait(false);
            return Fail(context, NodeErrorCategory.Validation, OutgoingMailCodes.ConnectionNotSendable, $"{(string.IsNullOrWhiteSpace(decision.ConnectionName) ? "This connection" : decision.ConnectionName)} is not approved for sending email.");
        }

        // 3. The attachment.
        OutgoingAttachment? attachment = null;
        if (options.Attachment is { } attachmentText)
        {
            var (loaded, problem) = await LoadAttachmentAsync(context, attachmentText, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                // F1: audit the refusal. A trial compose WITHOUT the attachment gives the recipient count and the (valid) addresses; if that fails too, the record carries neither.
                var trial = OutgoingMailComposer.TryCompose(new OutgoingMailDraft(facts.SendAs, options.To, options.Cc, options.Bcc, options.ReplyTo, options.Subject, options.Body, options.Format), null, out var trialMail, out _) ? trialMail : null;
                if (problem.Code is OutgoingMailCodes.AttachmentNotFound or OutgoingMailCodes.AttachmentTooLarge)
                {
                    await AuditAsync(context, projectId, connectionId, null, null, problem.Code, clock, null, options, trial, cancellationToken).ConfigureAwait(false);
                }

                return Fail(context, problem.Code == "ATTACHMENT_UNAVAILABLE" ? NodeErrorCategory.Transient : NodeErrorCategory.Validation, problem.Code, problem.Message);
            }

            attachment = loaded;
        }

        // 4. Compose and validate.
        var draft = new OutgoingMailDraft(facts.SendAs, options.To, options.Cc, options.Bcc, options.ReplyTo, options.Subject, options.Body, options.Format);
        if (!OutgoingMailComposer.TryCompose(draft, attachment, out var mail, out var composeProblem) || mail is null)
        {
            _logger.LogWarning("Node {NodeId}: email.send refused the message ({Code}).", context.NodeId, composeProblem!.Code);
            await AuditAsync(context, projectId, connectionId, null, null, composeProblem.Code, clock, null, options, null, cancellationToken).ConfigureAwait(false);
            return Fail(context, NodeErrorCategory.Validation, composeProblem.Code, composeProblem.Message);
        }

        // 5. Claim the send (the send-once record). A store failure sends nothing.
        EmailSendClaimResult claim;
        try
        {
            claim = await _store.ClaimAsync(context.TenantId, context.RunId, context.NodeId, context.NodeVisitCount, connectionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Node {NodeId}: email.send could not claim its send record ({FailureType}); nothing was sent.", context.NodeId, ex.GetType().Name);
            return Fail(context, NodeErrorCategory.Transient, OutgoingMailCodes.RecordUnavailable, "The send record could not be written, so the email was not sent.");
        }

        switch (claim.Outcome)
        {
            case EmailSendClaim.AlreadySent when claim.ResultJson is not null:
                _logger.LogInformation("Node {NodeId}: email.send found its recorded result; nothing was sent again.", context.NodeId);
                return NodeResult.Succeeded(context.NodeId, claim.ResultJson, SummaryOf(mail.RecipientCount));
            case EmailSendClaim.AlreadyFailed:
                return claim.ErrorCode == MailSendErrorCodes.OutcomeUnknown
                    ? Fail(context, NodeErrorCategory.ToolFailure, MailSendErrorCodes.OutcomeUnknown, MailSendErrorText.For(MailSendErrorCodes.OutcomeUnknown), recipientCount: mail.RecipientCount)
                    : Fail(context, NodeErrorCategory.ToolFailure, claim.ErrorCode ?? OutgoingMailCodes.AlreadyAttempted, "An earlier attempt of this step failed and the email was not sent again.", recipientCount: mail.RecipientCount);
            case EmailSendClaim.InDoubt:
            case EmailSendClaim.AlreadySent:
                _logger.LogWarning("Node {NodeId}: email.send found an earlier attempt with no recorded outcome; nothing was sent again.", context.NodeId);
                return Fail(context, NodeErrorCategory.ToolFailure, OutgoingMailCodes.AlreadyAttempted, "An earlier attempt of this step started sending and its result is unknown, so the email was not sent again.", recipientCount: mail.RecipientCount);
        }

        // 6. The login for this one send.
        var login = await _logins.AcquireAsync(new SmtpLoginRequest(context.TenantId, context.RunId, connectionId, facts.RevisionId, facts.ScopeName, facts.SmtpServer, facts.SmtpPort), cancellationToken).ConfigureAwait(false);
        if (login.Lease is not { } lease)
        {
            var code = login.Code ?? OutgoingMailCodes.LoginRefused;
            await FinishFailedAsync(context, login.LinkId, login.LinkRevisionId, code).ConfigureAwait(false);
            await AuditAsync(context, projectId, connectionId, login.LinkId, login.LinkRevisionId, code, clock, mail, options, mail, cancellationToken).ConfigureAwait(false);
            return Fail(context, NodeErrorCategory.CredentialFailure, code, LoginMessage(code, facts.Name), recipientCount: mail.RecipientCount);
        }

        await using (lease.ConfigureAwait(false))
        {
            try
            {
                await _audit.RecordAsync(BuildAudit(context, projectId, connectionId, lease.LinkId, lease.LinkRevisionId, null, clock, mail, options), required: true, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Node {NodeId}: email.send could not write its audit record ({FailureType}); nothing was sent.", context.NodeId, EmailSendAudit.Describe(ex));
                await FinishFailedAsync(context, lease.LinkId, lease.LinkRevisionId, AuditUnavailableCode).ConfigureAwait(false);
                return Fail(context, NodeErrorCategory.Transient, AuditUnavailableCode, "The audit record could not be written, so the email was not sent.", recipientCount: mail.RecipientCount);
            }

            // 7. One send attempt.
            MailSendResult sent;
            try
            {
                sent = await _sender.SendAsync(new SmtpTarget(facts.SmtpServer, facts.SmtpPort, facts.SmtpSecurity), lease.Credential, mail, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var code = ex is MailboxException mailbox ? mailbox.Code : ex is OperationCanceledException ? MailboxErrorCodes.Timeout : MailboxErrorCodes.ProtocolError;
                _logger.LogWarning("Node {NodeId}: email.send failed for run {RunId} on connection {ConnectionId} with {Code} ({RecipientCount} recipients).", context.NodeId, context.RunId, connectionId, code, mail.RecipientCount);
                await FinishFailedAsync(context, lease.LinkId, lease.LinkRevisionId, code).ConfigureAwait(false);
                await AuditAsync(context, projectId, connectionId, lease.LinkId, lease.LinkRevisionId, code, clock, mail, options, mail, cancellationToken).ConfigureAwait(false);
                return Fail(context, NodeErrorCategory.ToolFailure, code, MailSendErrorText.For(code), recipientCount: mail.RecipientCount);
            }

            var loginName = await LoginNameAsync(context, connectionId, cancellationToken).ConfigureAwait(false);
            var outputJson = SuccessJson(mail, sent, loginName, attachment);
            try
            {
                await _store.CompleteSentAsync(context.RunId, context.NodeId, context.NodeVisitCount, lease.LinkId, lease.LinkRevisionId, sent.MessageId, mail.RecipientCount, outputJson, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The email is out. The row stays Sending, so a re-run of this activity finds it in doubt and sends nothing.
                _logger.LogError("Node {NodeId}: email.send sent the message but could not record the result ({FailureType}).", context.NodeId, ex.GetType().Name);
            }

            _logger.LogInformation("Node {NodeId}: email.send sent for run {RunId} on connection {ConnectionId} to {RecipientCount} recipients.", context.NodeId, context.RunId, connectionId, mail.RecipientCount);
            return NodeResult.Succeeded(context.NodeId, outputJson, SummaryOf(mail.RecipientCount));
        }
    }

    /// <summary>Loads the attachment through the one run scoping rule.</summary>
    /// <param name="context">The node context.</param>
    /// <param name="text">The resolved Attachment property.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The attachment, or a problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse one artifact id strictly (anything else is ATTACHMENT_NOT_FOUND).
    /// 2. Apply the shared scoping rule: the run's own file (or an attachment the run may read), same tenant and project; every unreachable case is the same ATTACHMENT_NOT_FOUND.
    /// 3. A size over 10 MB is ATTACHMENT_TOO_LARGE before any byte is read; read the plaintext (a store failure is ATTACHMENT_UNAVAILABLE).
    /// </remarks>
    private async Task<(OutgoingAttachment? Attachment, OutgoingMailProblem? Problem)> LoadAttachmentAsync(NodeContext context, string text, CancellationToken cancellationToken)
    {
        var notFound = new OutgoingMailProblem(OutgoingMailCodes.AttachmentNotFound, "The file to attach was not found among this run's files.");
        if (!ReadTableNodeOptions.TryParseArtifactId(text, out var artifactId))
        {
            return (null, notFound);
        }

        RunArtifactScopeResult scoped;
        try
        {
            scoped = await _scope.ResolveAsync(context.TenantId, context.RunId, artifactId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: email.send could not scope artifact {ArtifactId} ({FailureType}).", context.NodeId, artifactId, ex.GetType().Name);
            return (null, new OutgoingMailProblem("ATTACHMENT_UNAVAILABLE", "The file to attach could not be read right now."));
        }

        if (scoped.Metadata is not { } metadata)
        {
            return (null, notFound);
        }

        if (metadata.SizeBytes > OutgoingMailLimits.MaxAttachmentBytes)
        {
            return (null, new OutgoingMailProblem(OutgoingMailCodes.AttachmentTooLarge, "The file to attach is larger than 10 MB."));
        }

        byte[] bytes;
        try
        {
            bytes = await _artifacts.ReadPlaintextAsync(metadata, cancellationToken).ConfigureAwait(false);
        }
        catch (ArtifactException ex) when (ex.Code == ArtifactErrorCodes.NotFound)
        {
            return (null, notFound);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: email.send could not read artifact {ArtifactId} ({FailureType}).", context.NodeId, artifactId, ex.GetType().Name);
            return (null, new OutgoingMailProblem("ATTACHMENT_UNAVAILABLE", "The file to attach could not be read right now."));
        }

        var (name, contentType) = metadata.ContentType switch
        {
            ArtifactContentTypes.Csv => ("results.csv", ArtifactContentTypes.Csv),
            ArtifactContentTypes.Xlsx => ("results.xlsx", ArtifactContentTypes.Xlsx),
            ArtifactContentTypes.Pdf => ("document.pdf", ArtifactContentTypes.Pdf),
            ArtifactContentTypes.Json => ("results.json", ArtifactContentTypes.Json),
            ArtifactContentTypes.Tiff => ("image.tiff", ArtifactContentTypes.Tiff),
            _ => ("attachment.bin", ArtifactContentTypes.OctetStream),
        };
        return (new OutgoingAttachment(name, contentType, bytes), null);
    }

    /// <summary>Reads the link's login name for the run page (never the vault entry); null on any failure.</summary>
    private async Task<string?> LoginNameAsync(NodeContext context, Guid connectionId, CancellationToken cancellationToken)
    {
        if (_loginNames is null)
        {
            return null;
        }

        try
        {
            return (await _loginNames.FindAsync(context.TenantId, context.RunId, connectionId, cancellationToken).ConfigureAwait(false))?.LoginName;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Node {NodeId}: email.send could not read the login name ({FailureType}).", context.NodeId, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Records Failed in the send-once record (best effort; the failure result is returned either way).</summary>
    private async Task FinishFailedAsync(NodeContext context, Guid? linkId, Guid? linkRevisionId, string code)
    {
        try
        {
            await _store.CompleteFailedAsync(context.RunId, context.NodeId, context.NodeVisitCount, linkId, linkRevisionId, code, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError("Node {NodeId}: email.send could not record its failure ({FailureType}).", context.NodeId, ex.GetType().Name);
        }
    }

    /// <summary>Writes a Denied or Error audit record, best effort.</summary>
    private async Task AuditAsync(NodeContext context, Guid? projectId, Guid connectionId, Guid? linkId, Guid? linkRevisionId, string code, Stopwatch clock, OutgoingMail? composed, EmailSendNodeOptions options, OutgoingMail? mailForAddresses, CancellationToken cancellationToken)
    {
        try
        {
            await _audit.RecordAsync(BuildAudit(context, projectId, connectionId, linkId, linkRevisionId, code, clock, mailForAddresses ?? composed, options), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Node {NodeId}: email.send could not write its refusal audit record ({FailureType}).", context.NodeId, ex.GetType().Name);
        }
    }

    /// <summary>Builds the audit record: ids, counts and addresses; never a body, subject, attachment or secret.</summary>
    private static EmailSendAuditRecord BuildAudit(NodeContext context, Guid? projectId, Guid connectionId, Guid? linkId, Guid? linkRevisionId, string? code, Stopwatch clock, OutgoingMail? mail, EmailSendNodeOptions options) =>
        new(
            context.TenantId, context.RunId, context.NodeId, projectId, connectionId, linkId, linkRevisionId, code, (int)Math.Min(clock.ElapsedMilliseconds, int.MaxValue), mail?.RecipientCount ?? 0,
            Joined(mail?.To), Joined(mail?.Cc), Joined(mail?.Bcc), mail?.Attachment is not null, string.Equals(options.Format, OutgoingMailComposer.FormatHtml, StringComparison.Ordinal),
            RecipientListSha256: mail is null ? null : ListHash(mail));

    /// <summary>The SHA-256 (lower-case hex) of the FULL recipient lists: To, Cc and Bcc joined with ';' and separated by a line feed. It lets an investigator prove which list was sent when the stored text was cut.</summary>
    /// <param name="mail">The composed message.</param>
    /// <returns>64 hex characters.</returns>
    /// <remarks>Steps: join each list with ';', join the three with a line feed, hash the UTF-8 bytes.</remarks>
    internal static string ListHash(OutgoingMail mail)
    {
        var full = string.Join('\n', string.Join(';', mail.To), string.Join(';', mail.Cc), string.Join(';', mail.Bcc));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(full))).ToLowerInvariant();
    }

    /// <summary>The longest address list text the audit record keeps (the catalog's attribute limit).</summary>
    internal const int MaxAuditListChars = 2000;

    /// <summary>Joins addresses with ';' and cuts the text on an ADDRESS BOUNDARY at no more than 2,000 characters (never in the middle of an address); null for none.</summary>
    /// <param name="addresses">The addresses.</param>
    /// <returns>The joined text, or null when there are none.</returns>
    /// <remarks>Steps: add whole addresses in order while the text, with its separators, stays within the limit; the first address that would not fit ends the list. The full count and a hash of the full list are separate fields.</remarks>
    internal static string? Joined(IReadOnlyList<string>? addresses)
    {
        if (addresses is null || addresses.Count == 0)
        {
            return null;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var address in addresses)
        {
            var needed = address.Length + (builder.Length == 0 ? 0 : 1);
            if (builder.Length + needed > MaxAuditListChars)
            {
                break;
            }

            if (builder.Length > 0)
            {
                builder.Append(';');
            }

            builder.Append(address);
        }

        return builder.Length == 0 ? null : builder.ToString();
    }

    /// <summary>The summary line of a sent email (a count only: addresses are personal data and summaries are surfaced in run history).</summary>
    private static string SummaryOf(int recipientCount) => string.Create(CultureInfo.InvariantCulture, $"Sent an email to {recipientCount} recipient(s).");

    /// <summary>The plain sentence of a login refusal.</summary>
    private static string LoginMessage(string code, string connectionName) => code switch
    {
        "PROJECT_NOT_LINKED" or "OPERATION_NOT_ALLOWED" or "SEND_NOT_ALLOWED" or "LINK_LOGIN_INVALID" => $"This project is not allowed to send from {connectionName}.",
        "CONNECTION_NOT_SENDABLE" => $"{connectionName} is not approved for sending email.",
        "LOGIN_NOT_IN_VAULT" => "The login for this connection is not in the vault yet. Ask your vault team to store it.",
        "HOST_NOT_LISTED" or "HOST_MISMATCH" => "The mail server is not the one this connection was approved for, so no login was issued.",
        MailboxErrorCodes.SecretShapeInvalid => MailSendErrorText.For(MailboxErrorCodes.SecretShapeInvalid),
        _ => "The login for this connection could not be issued, so the email was not sent.",
    };

    /// <summary>Builds the failure result: the failure always carries { sent: false, error } so a "Continue and record the error" step has outputs for later bindings.</summary>
    private static NodeResult Fail(NodeContext context, NodeErrorCategory category, string code, string message, int recipientCount = 0)
    {
        var json = new JsonObject
        {
            ["sent"] = false,
            ["messageId"] = null,
            ["recipientCount"] = recipientCount,
            ["error"] = message,
            ["errorCode"] = code,
        };
        return NodeResult.Failed(context.NodeId, category, $"{code}: {message}", json.ToJsonString());
    }

    /// <summary>Builds the success output, including the email as sent for the run page.</summary>
    private static string SuccessJson(OutgoingMail mail, MailSendResult sent, string? loginName, OutgoingAttachment? attachment)
    {
        var isHtml = mail.HtmlBody is not null;
        var body = isHtml ? mail.HtmlBody! : mail.TextBody;
        var truncated = body.Length > MaxOutputBodyChars;
        var email = new JsonObject
        {
            ["from"] = mail.From,
            ["to"] = new JsonArray(mail.To.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
            ["cc"] = new JsonArray(mail.Cc.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
            ["bcc"] = new JsonArray(mail.Bcc.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray()),
            ["replyTo"] = mail.ReplyTo,
            ["subject"] = mail.Subject,
            ["format"] = isHtml ? OutgoingMailComposer.FormatHtml : OutgoingMailComposer.FormatPlain,
            ["body"] = truncated ? body[..MaxOutputBodyChars] : body,
            ["bodyTruncated"] = truncated,
            ["attachment"] = attachment is null ? null : new JsonObject { ["name"] = attachment.FileName, ["sizeBytes"] = attachment.Content.LongLength },
            ["sentAt"] = sent.SentAt.UtcDateTime.ToString("o", CultureInfo.InvariantCulture),
            ["login"] = loginName,
        };
        var output = new JsonObject
        {
            ["sent"] = true,
            ["messageId"] = sent.MessageId,
            ["recipientCount"] = mail.RecipientCount,
            ["error"] = null,
            ["email"] = email,
        };
        return output.ToJsonString();
    }
}
