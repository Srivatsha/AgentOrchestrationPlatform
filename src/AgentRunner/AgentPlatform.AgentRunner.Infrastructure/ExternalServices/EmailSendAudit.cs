// File: EmailSendAudit.cs
// The platform audit of the "Send email" step (build-send-email-step, owner audit rule 2026-11-18): the event type email.sent (category "email") and the writer over the shared
// platform audit (IAuditWriter). One record per send attempt, granted and denied alike:
//   * Granted: written BEFORE the connection is opened (a required write; a failed write means nothing is sent). It records who sends what where: run, node, tenant, project, connection,
//     link id and revision, the FULL recipient count and the To, Cc and Bcc addresses (each list cut on an address boundary at 2,000 characters, never mid-address), a SHA-256 of the full
//     lists (recipientListSha256), whether a file was attached and whether the message is HTML.
//   * Denied (best effort): not linked, the link does not allow sending, the connection is not approved for sending, the login was refused, or the message was refused before sending
//     (header injection, an invalid address, the recipient bound, the subject, the body, an attachment that is not this run's file or is too large; security review F1). Error (best effort): the server refused or
//     the connection failed after the Granted record. The reason code is the stable code of the failure.
//   * NEVER the body, the subject, the attachment content or name, a secret, a token, a vault path or a key id.
// The caller is the Runner's registered service client acting for the tenant, built explicitly because an activity has no HTTP request. A connection test send (no run) is correlated by
// the signed-in user's id carried as callerUserId.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The audit event type of a send.</summary>
public sealed class EmailSendAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The event type of one send attempt (any outcome).</summary>
    public const string EmailSent = "email.sent";

    /// <summary>The category.</summary>
    public const string Category = "email";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            EmailSent,
            Category,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("linkId", loggable: true),
            AuditAttributeSpec.Identifier("linkRevisionId", loggable: true),
            AuditAttributeSpec.Integer("recipientCount", loggable: true),
            AuditAttributeSpec.Text("to", 2000),
            AuditAttributeSpec.Text("cc", 2000),
            AuditAttributeSpec.Text("bcc", 2000),
            AuditAttributeSpec.Text("recipientListSha256", 64),
            AuditAttributeSpec.Flag("hasAttachment", loggable: true),
            AuditAttributeSpec.Flag("html", loggable: true),
            AuditAttributeSpec.Flag("test", loggable: true),
            AuditAttributeSpec.Identifier("callerUserId", loggable: true)),
    };
}

/// <summary>The fail-closed audit of a host that composed no platform audit: a required write throws, so nothing is ever sent without a record.</summary>
public sealed class UnavailableEmailSendAudit : IEmailSendAudit
{
    /// <inheritdoc/>
    /// <remarks>Steps: a required write throws InvalidOperationException (the step then fails and sends nothing); an optional write is dropped.</remarks>
    public Task RecordAsync(EmailSendAuditRecord record, bool required, CancellationToken cancellationToken) =>
        required ? throw new InvalidOperationException("No platform audit is configured for email sending.") : Task.CompletedTask;
}

/// <summary>Writes send events through the shared audit writer.</summary>
public sealed class EmailSendAudit : IEmailSendAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly ILogger<EmailSendAudit> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public EmailSendAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, ILogger<EmailSendAudit> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the run's tenant, correlated by the run id (a test send has no run: correlated by the connection id).
    /// 2. Build the attributes from the record, skipping null values. The outcome is Granted without a reason, Denied for a refusal of authority and Error for everything else.
    /// 3. Append. A failure throws when required, otherwise it is logged by exception type and swallowed.
    /// </remarks>
    public async Task RecordAsync(EmailSendAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var attributes = new Dictionary<string, object?>();
        Put(attributes, "connectionId", record.ConnectionId);
        Put(attributes, "linkId", record.LinkId);
        Put(attributes, "linkRevisionId", record.LinkRevisionId);
        Put(attributes, "recipientCount", record.RecipientCount);
        Put(attributes, "to", record.To);
        Put(attributes, "cc", record.Cc);
        Put(attributes, "bcc", record.Bcc);
        Put(attributes, "recipientListSha256", record.RecipientListSha256);
        Put(attributes, "hasAttachment", record.HasAttachment);
        Put(attributes, "html", record.IsHtml);
        Put(attributes, "test", record.IsTest ? true : null);
        Put(attributes, "callerUserId", record.CallerUserId);

        var correlation = record.RunId == Guid.Empty ? record.ConnectionId.ToString("D") : record.RunId.ToString("D");
        var auditEvent = new AuditEvent
        {
            Category = EmailSendAuditEventTypes.Category,
            EventType = EmailSendAuditEventTypes.EmailSent,
            Outcome = OutcomeOf(record.ReasonCode),
            ReasonCode = record.ReasonCode,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            RunId = record.RunId == Guid.Empty ? null : record.RunId,
            NodeId = record.NodeId,
            DurationMs = record.DurationMs,
            Caller = _contexts.ForService(_clientId, record.TenantId, correlation),
            Attributes = attributes,
        };
        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The email.sent audit event could not be written ({FailureType}); the result stands.", ex.GetType().Name);
        }
    }

    /// <summary>The outcome a reason code maps to.</summary>
    /// <param name="reasonCode">The code, or null for a granted send.</param>
    /// <returns>Granted for no code; Denied for an authority refusal; Error otherwise.</returns>
    public static AuditOutcome OutcomeOf(string? reasonCode) => reasonCode switch
    {
        null => AuditOutcome.Granted,
        "PROJECT_NOT_LINKED" or "SEND_NOT_ALLOWED" or "OPERATION_NOT_ALLOWED" or "CONNECTION_NOT_SENDABLE" or "LINK_LOGIN_INVALID" or "LOGIN_REFUSED" or "LOGIN_NOT_IN_VAULT" or "HOST_NOT_LISTED" or "HOST_MISMATCH"
            or "HEADER_INVALID" or "ADDRESS_INVALID" or "RECIPIENT_COUNT" or "SUBJECT_INVALID" or "BODY_INVALID" or "ATTACHMENT_NOT_FOUND" or "ATTACHMENT_TOO_LARGE" => AuditOutcome.Denied,
        _ => AuditOutcome.Error,
    };

    /// <summary>Adds an attribute when the value is not null.</summary>
    /// <param name="attributes">The attribute bag.</param>
    /// <param name="name">The attribute name.</param>
    /// <param name="value">The value.</param>
    private static void Put(Dictionary<string, object?> attributes, string name, object? value)
    {
        if (value is not null)
        {
            attributes[name] = value;
        }
    }
}
