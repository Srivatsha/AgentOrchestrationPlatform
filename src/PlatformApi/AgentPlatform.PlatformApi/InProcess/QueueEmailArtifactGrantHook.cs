// File: QueueEmailArtifactGrantHook.cs
// The Platform API's implementation of the queue consumer's pre-dispatch hook for email-born items (build-queue-consumer; threat note queue-consumer.md QC26 to QC31; email intake
// Q1 and EI-C27). When the consumer starts a run for a queue item that an email intake message created, the run must be allowed to read that message's attachments BEFORE its
// orchestration is dispatched (the workflow may read them in its first step), and the grant row has a foreign key to the run row, so it is written by the one start seam after the
// run row exists and before dispatch (IRunPreDispatchContributor). This file is the email-specific half; the Gateway seam and the consumer cycle know nothing about email.
//
// The message is derived SERVER-SIDE: intake.Messages WHERE QueueItemId = the claimed item AND TenantId = the queue's tenant AND ProjectId = the queue's project (the cycle already
// proved the queue's project is the workflow's). NEVER the item's Reference (anyone with queues.manage can add an item with any Reference). A NULL project never matches. An item with
// no matching message gets no grant and its run starts normally.
//
// Outcomes (all fixed codes, ids only in the audit):
//   no message                         nothing written, the run starts.
//   svc.intake.grant-artifacts missing UnauthorizedAccessException: the consumer defers the item (CONSUMER_DENIED) without a retry; nothing starts.
//   audit write fails (REQUIRED)       RunPreDispatchDeferredException(AUDIT_UNAVAILABLE): nothing starts, the claim is released without consuming a retry.
//   grant refused (project moved)      Denied audit, RunPreDispatchRefusedException(ATTACHMENT_GRANT_REFUSED): the item fails with that code, nothing starts.
//   grant store failure                RunPreDispatchDeferredException(GRANT_UNAVAILABLE): nothing starts, released without a retry.
// The audit row intake.artifact-grant.created is written BEFORE the grant (Granted), and followed by a Denied/Error row under the same ids when the grant then does not stand
// (docs/audit.md: a Granted followed by a Denied for the same ids means it was NOT applied).

namespace AgentPlatform.PlatformApi.InProcess;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Gives the start of an email-born queue item's run its attachment grant.</summary>
public sealed class QueueEmailArtifactGrantHook : IQueueItemRunStartHook
{
    /// <summary>The service permission that gates the grant; held only by the queue-consumer account (migration 0060).</summary>
    public const string GrantPermission = "svc.intake.grant-artifacts";

    /// <summary>Reason code: the grant could not stand (tenant or project of the message and the run do not match).</summary>
    public const string GrantRefused = "ATTACHMENT_GRANT_REFUSED";

    /// <summary>Reason code: the required audit write failed.</summary>
    public const string AuditUnavailable = "AUDIT_UNAVAILABLE";

    /// <summary>Reason code: the grant store failed.</summary>
    public const string GrantUnavailable = "GRANT_UNAVAILABLE";

    /// <summary>Reason code: more than one message claims the item.</summary>
    public const string MessageAmbiguous = "MESSAGE_AMBIGUOUS";

    private readonly IQueueItemMessageLookup _lookup;
    private readonly IMessageArtifactGrantStore _grants;
    private readonly IPrincipalPermissionChecker _permissions;
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _callers;
    private readonly ILogger<QueueEmailArtifactGrantHook> _logger;

    /// <summary>Creates the hook.</summary>
    /// <param name="lookup">Finds the message of an item server-side.</param>
    /// <param name="grants">Writes the grant (it also checks tenant and project of message and run).</param>
    /// <param name="permissions">The database-backed service permission check.</param>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="callers">Builds the explicit queue-consumer caller context.</param>
    /// <param name="logger">Operational log (ids and exception types only).</param>
    public QueueEmailArtifactGrantHook(
        IQueueItemMessageLookup lookup,
        IMessageArtifactGrantStore grants,
        IPrincipalPermissionChecker permissions,
        IAuditWriter writer,
        AuditCallerContextBuilder callers,
        ILogger<QueueEmailArtifactGrantHook> logger)
    {
        _lookup = lookup;
        _grants = grants;
        _permissions = permissions;
        _writer = writer;
        _callers = callers;
        _logger = logger;
    }

    /// <inheritdoc/>
    public IRunPreDispatchContributor? ForItem(QueueItemRunContext context) => new Contributor(this, context);

    /// <summary>The per-item contributor.</summary>
    private sealed class Contributor : IRunPreDispatchContributor
    {
        private readonly QueueEmailArtifactGrantHook _owner;
        private readonly QueueItemRunContext _item;

        /// <summary>Creates the contributor for one item.</summary>
        /// <param name="owner">The hook.</param>
        /// <param name="item">The item's ids.</param>
        public Contributor(QueueEmailArtifactGrantHook owner, QueueItemRunContext item)
        {
            _owner = owner;
            _item = item;
        }

        /// <inheritdoc/>
        /// <remarks>
        /// Steps:
        /// 1. Find the message server-side (tenant, project, item); none: return (the run starts normally). More than one: refuse.
        /// 2. Check svc.intake.grant-artifacts for the queue-consumer account in the tenant; missing: UnauthorizedAccessException (the consumer defers the item).
        /// 3. Write the REQUIRED audit row (Granted); a failure defers without a retry.
        /// 4. Write the grant through the grant store (it re-checks tenant and project of message and run). Not granted: write the Denied row and refuse; a store failure: write the Error row and defer.
        /// </remarks>
        public async Task BeforeDispatchAsync(RunPreDispatchContext context, CancellationToken cancellationToken)
        {
            Guid? messageId;
            try
            {
                messageId = await _owner._lookup.FindMessageIdAsync(_item.TenantId, _item.ProjectId, _item.ItemId, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                _owner._logger.LogError("Queue item {ItemId}: more than one intake message claims it; no attachment grant is written and the run does not start.", _item.ItemId);
                throw new RunPreDispatchRefusedException(MessageAmbiguous);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _owner._logger.LogError("Queue item {ItemId}: the intake message lookup failed ({FailureType}); the run does not start.", _item.ItemId, ex.GetType().Name);
                throw new RunPreDispatchDeferredException(GrantUnavailable);
            }

            if (messageId is not { } message)
            {
                return;
            }

            var principal = CallerPrincipal.ForService(_item.TenantId, QueueConsumerAccount.Id, QueueConsumerAccount.ClientId);
            if (!await _owner._permissions.HasPermissionAsync(principal, GrantPermission).ConfigureAwait(false))
            {
                _owner._logger.LogError("Service {Client} denied {Permission}: queue item {ItemId} came from an email and its run cannot be granted the attachments, so it does not start.", QueueConsumerAccount.ClientId, GrantPermission, _item.ItemId);
                throw new UnauthorizedAccessException($"The {QueueConsumerAccount.ClientId} service account does not hold {GrantPermission}.");
            }

            try
            {
                await _owner.WriteAuditAsync(_item, message, context.RunId, AuditOutcome.Granted, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _owner._logger.LogError("The attachment grant audit of queue item {ItemId} could not be written ({FailureType}); the run does not start.", _item.ItemId, ex.GetType().Name);
                throw new RunPreDispatchDeferredException(AuditUnavailable);
            }

            bool granted;
            try
            {
                granted = await _owner._grants.GrantAsync(_item.TenantId, message, context.RunId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _owner._logger.LogError("The attachment grant of queue item {ItemId} could not be written ({FailureType}); the run does not start.", _item.ItemId, ex.GetType().Name);
                await _owner.TryWriteAuditAsync(_item, message, context.RunId, AuditOutcome.Error, GrantUnavailable, cancellationToken).ConfigureAwait(false);
                throw new RunPreDispatchDeferredException(GrantUnavailable);
            }

            if (!granted)
            {
                _owner._logger.LogWarning("The attachment grant of queue item {ItemId} was refused (the message and the run do not share tenant and project); the run does not start.", _item.ItemId);
                await _owner.TryWriteAuditAsync(_item, message, context.RunId, AuditOutcome.Denied, GrantRefused, cancellationToken).ConfigureAwait(false);
                throw new RunPreDispatchRefusedException(GrantRefused);
            }
        }
    }

    /// <summary>Writes intake.artifact-grant.created as the queue-consumer service principal. A failure propagates (the caller decides).</summary>
    /// <param name="item">The item's ids.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="runId">The run.</param>
    /// <param name="outcome">Granted before the grant; Denied or Error when it then did not stand.</param>
    /// <param name="reasonCode">The fixed reason code for a non-granted row; null for Granted.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the row is written.</returns>
    /// <remarks>Steps: build the event with typed tenant, project, workflow and run, the explicit service caller, and ids-only attributes (messageId, itemId, runId, triggerId); append.</remarks>
    private Task WriteAuditAsync(QueueItemRunContext item, Guid messageId, Guid runId, AuditOutcome outcome, string? reasonCode, CancellationToken cancellationToken) =>
        _writer.AppendAsync(
            new AuditEvent
            {
                Category = QueueConsumerAuditEventTypes.IntakeCategory,
                EventType = QueueConsumerAuditEventTypes.ArtifactGrantCreated,
                Outcome = outcome,
                ReasonCode = reasonCode,
                TenantId = item.TenantId,
                ProjectId = item.ProjectId,
                WorkflowId = item.WorkflowId,
                RunId = runId,
                Caller = _callers.ForService(QueueConsumerAccount.ClientId, item.TenantId) with { ServiceAccountId = QueueConsumerAccount.Id },
                Attributes = new Dictionary<string, object?>
                {
                    ["messageId"] = messageId,
                    ["itemId"] = item.ItemId,
                    ["runId"] = runId,
                    ["triggerId"] = item.TriggerId,
                },
            },
            cancellationToken);

    /// <summary>Best-effort form of <see cref="WriteAuditAsync"/> for the follow-up Denied or Error row: a failure is logged by exception type and swallowed.</summary>
    /// <param name="item">The item's ids.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="runId">The run.</param>
    /// <param name="outcome">Denied or Error.</param>
    /// <param name="reasonCode">The fixed reason code.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the write was attempted.</returns>
    private async Task TryWriteAuditAsync(QueueItemRunContext item, Guid messageId, Guid runId, AuditOutcome outcome, string reasonCode, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAuditAsync(item, messageId, runId, outcome, reasonCode, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The follow-up attachment grant audit of queue item {ItemId} could not be written ({FailureType}).", item.ItemId, ex.GetType().Name);
        }
    }
}
