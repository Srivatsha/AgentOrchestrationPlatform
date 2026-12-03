// File: IntakeAudit.cs
// The audit side of email intake (threat model section 7; control EI-C43): the event-type provider (registered by every host that composes intake, so the catalog
// accepts the events) and the IIntakeAudit writer over the platform's IAuditWriter. Attributes are allow-listed per event type: ids, counts, codes, the sender
// DOMAIN (A-label) and digests. There is no attribute that can hold an address, display name, subject, body, filename, folder name, secret, token, vault path or
// key id: the catalog refuses any attribute not declared here. The caller is the host's registered service client acting for the event's tenant.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.EmailIntake.Application;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>The audit event types of email intake.</summary>
public sealed class IntakeAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The credentials category (shared with the Runner's other credential deliveries).</summary>
    public const string CredentialsCategory = "credentials";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Def(IntakeAuditEvents.Created, Lifecycle()),
        Def(IntakeAuditEvents.Updated, Lifecycle()),
        Def(IntakeAuditEvents.Deleted, Lifecycle()),
        Def(IntakeAuditEvents.Started, AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Text("reason", 40, true)),
        Def(IntakeAuditEvents.Stopped, AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Text("reason", 40, true)),
        Def(IntakeAuditEvents.Paused, AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Text("reason", 40, true)),
        Def(
            IntakeAuditEvents.MessageAccepted,
            AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("messageId", true), AuditAttributeSpec.Text("senderDomain", 253, true),
            AuditAttributeSpec.Integer("attachmentsAccepted", true), AuditAttributeSpec.Integer("attachmentsRefused", true), AuditAttributeSpec.Integer("bytes", true),
            AuditAttributeSpec.Digest("contentSha256", true)),
        Def(
            IntakeAuditEvents.MessageRefused,
            AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("messageId", true), AuditAttributeSpec.Text("senderDomain", 253, true),
            AuditAttributeSpec.Text("reason", 40, true)),
        Def(
            IntakeAuditEvents.AttachmentRefused,
            AuditAttributeSpec.Identifier("messageId", true), AuditAttributeSpec.Text("reason", 40, true), AuditAttributeSpec.Text("extension", 10, true),
            AuditAttributeSpec.Text("sniffedKind", 10, true), AuditAttributeSpec.Integer("sizeBytes", true)),
        Def(
            IntakeAuditEvents.MessageDelivered,
            AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("messageId", true), AuditAttributeSpec.Identifier("queueItemId", true),
            AuditAttributeSpec.Identifier("runId", true)),
        Def(
            IntakeAuditEvents.MessageDeliveryAttempted,
            AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("messageId", true), AuditAttributeSpec.Identifier("queueItemId", true),
            AuditAttributeSpec.Identifier("runId", true)),
        Def(IntakeAuditEvents.UidValidityChanged, AuditAttributeSpec.Identifier("intakeId", true)),
        Def(IntakeAuditEvents.RateLimited, AuditAttributeSpec.Identifier("intakeId", true)),
        Def(
            IntakeAuditEvents.CycleCompleted,
            AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("intakeCycleId", true), AuditAttributeSpec.Integer("listed", true),
            AuditAttributeSpec.Integer("stored", true), AuditAttributeSpec.Integer("refused", true), AuditAttributeSpec.Integer("skipped", true),
            AuditAttributeSpec.Text("resultCode", 40, true)),
        AuditEventTypeDefinition.Of(
            IntakeAuditEvents.CredentialDelivered,
            CredentialsCategory,
            AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("intakeCycleId", true),
            AuditAttributeSpec.Identifier("mailboxJobId", true), AuditAttributeSpec.Text("purpose", 20, true), AuditAttributeSpec.Text("hostPolicy", 30, true),
            AuditAttributeSpec.Text("host", 260, true),
            // build-project-connections SE-P12: for a cycle lease a project link decided, the ISSUED scope name and the link and its revision.
            AuditAttributeSpec.Text("scopeName", 100, true), AuditAttributeSpec.Identifier("linkId", true), AuditAttributeSpec.Identifier("linkRevisionId", true)),
        // build-send-email-step: email.sent is declared HERE, not in the Runner, because two hosts write it: the Runner (every send attempt of the step and of "Send a test email to me") and the
        // Platform API (a refused send-test request, Denied). One definition, registered by every host that composes intake. Addresses are allowed in to, cc and bcc (the audit's purpose);
        // never a body, subject, attachment, secret, token, vault path or key id.
        AuditEventTypeDefinition.Of(
            IntakeAuditEvents.EmailSent,
            IntakeAuditEvents.EmailCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("linkId", loggable: true),
            AuditAttributeSpec.Identifier("linkRevisionId", loggable: true),
            AuditAttributeSpec.Integer("recipientCount", loggable: true),
            AuditAttributeSpec.Text("to", 2000),
            AuditAttributeSpec.Text("cc", 2000),
            AuditAttributeSpec.Text("bcc", 2000),
            // A Digest, not Text: a 64-character hex hash matches the secret guard's long-hex rule, so as Text every send with recipients was refused.
            AuditAttributeSpec.Digest("recipientListSha256"),
            AuditAttributeSpec.Flag("hasAttachment", loggable: true),
            AuditAttributeSpec.Flag("html", loggable: true),
            AuditAttributeSpec.Flag("test", loggable: true),
            AuditAttributeSpec.Identifier("callerUserId", loggable: true)),
        AuditEventTypeDefinition.Of(
            IntakeAuditEvents.MailboxDetailsSaved,
            IntakeAuditEvents.ConnectorsCategory,
            AuditAttributeSpec.Identifier("connectionId", true), AuditAttributeSpec.Identifier("revisionId", true), AuditAttributeSpec.Text("protocol", 10, true),
            AuditAttributeSpec.Text("host", 260, true)),
    };

    /// <summary>The lifecycle attributes.</summary>
    private static AuditAttributeSpec[] Lifecycle() => new[]
    {
        AuditAttributeSpec.Identifier("intakeId", true), AuditAttributeSpec.Identifier("projectId", true), AuditAttributeSpec.Identifier("connectionId", true),
        AuditAttributeSpec.Text("targetKind", 20, true), AuditAttributeSpec.Identifier("targetId", true),
    };

    /// <summary>An intake-category definition.</summary>
    private static AuditEventTypeDefinition Def(string eventType, params AuditAttributeSpec[] attributes) => AuditEventTypeDefinition.Of(eventType, IntakeAuditEvents.Category, attributes);
}

/// <summary>Writes intake audit events through the platform audit.</summary>
public sealed class IntakeAuditWriter : IIntakeAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCoalescingWriter? _coalescing;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly ILogger<IntakeAuditWriter> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The audit writer.</param>
    /// <param name="contexts">The caller-context builder.</param>
    /// <param name="clientId">The host's registered service client id (agent-runner or email-intake).</param>
    /// <param name="logger">The logger.</param>
    /// <param name="coalescing">The coalescing writer, when registered.</param>
    public IntakeAuditWriter(IAuditWriter writer, AuditCallerContextBuilder contexts, string clientId, ILogger<IntakeAuditWriter> logger, IAuditCoalescingWriter? coalescing = null)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = clientId;
        _logger = logger;
        _coalescing = coalescing;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: build the AuditEvent (null attributes dropped, outcome mapped); append; a failure throws only when required (the caller withholds the action).</remarks>
    public async Task WriteAsync(IntakeAuditRecord record, bool required, CancellationToken cancellationToken)
    {
        try
        {
            await _writer.AppendAsync(Build(record), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("Intake audit event {EventType} could not be written ({FailureType}).", record.EventType, ex.GetType().Name);
        }
    }

    /// <inheritdoc/>
    public async Task WriteCoalescedAsync(IntakeAuditRecord record, string key, CancellationToken cancellationToken)
    {
        try
        {
            if (_coalescing is not null)
            {
                await _coalescing.AppendCoalescedAsync(Build(record), key, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _writer.AppendAsync(Build(record), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Intake audit event {EventType} could not be written ({FailureType}).", record.EventType, ex.GetType().Name);
        }
    }

    /// <summary>Builds the platform event.</summary>
    private AuditEvent Build(IntakeAuditRecord record) => new()
    {
        Category = record.EventType == IntakeAuditEvents.CredentialDelivered ? IntakeAuditEventTypes.CredentialsCategory
            : record.EventType is IntakeAuditEvents.TestRequested or IntakeAuditEvents.MailboxDetailsSaved ? IntakeAuditEvents.ConnectorsCategory
            : record.EventType == IntakeAuditEvents.EmailSent ? IntakeAuditEvents.EmailCategory
            : IntakeAuditEvents.Category,
        EventType = record.EventType,
        Outcome = record.Outcome switch
        {
            IntakeAuditEvents.Denied => AuditOutcome.Denied,
            IntakeAuditEvents.Error => AuditOutcome.Error,
            _ => AuditOutcome.Granted,
        },
        ReasonCode = record.ReasonCode,
        TenantId = record.TenantId,
        ProjectId = record.ProjectId,
        Caller = record.UserActor ? null : _contexts.ForService(_clientId, record.TenantId),
        Attributes = record.Attributes.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value),
    };
}
