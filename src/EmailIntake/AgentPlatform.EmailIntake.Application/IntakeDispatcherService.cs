// File: IntakeDispatcherService.cs
// The Platform API's intake dispatcher (threat model 5.6; controls EI-C36, EI-C38, EI-C39, EI-C43): it turns Stored messages (the outbox in intake.Messages) into a
// queue item or a run, exactly once, acting as the registered service account email-intake for the message's tenant (derived from the row, never from input).
//   * Every message: the intake must exist and be Running (otherwise the message waits); the account must STILL hold svc.queues.add-for-intake or
//     svc.runs.start-for-intake (checked per message, so revoking the permission stops intake at once: PERMISSION_REVOKED); the target queue or workflow is RE-READ
//     and must be in the intake's project (TARGET_GONE, TARGET_PROJECT_MISMATCH). A failure marks the message Failed, pauses the intake and is audited.
//   * Queue: one transaction inserts the queue item with Reference email:<MessageId> (the filtered unique index (QueueId, Reference) makes a retry return the existing
//     item) and moves the message to Delivered.
//   * Workflow: the run starter reserves the idempotency key email:<MessageId> (a retry after the run started finds the completed reservation and starts nothing),
//     records IntakeMessageId on the run row, then the message moves to Delivered.
// The host service runs this under the SQL lease platformapi:intake-dispatcher (one dispatcher at a time; the transitions are fenced anyway).

using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>A Stored message waiting for dispatch.</summary>
/// <param name="MessageId">The message.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="PayloadJson">The payload.</param>
public sealed record DispatchCandidate(Guid MessageId, Guid TenantId, Guid IntakeId, string PayloadJson);

/// <summary>The current target facts of an intake (re-read for every message).</summary>
/// <param name="Status">The intake status.</param>
/// <param name="ProjectId">The intake's project.</param>
/// <param name="TargetKind">Queue or Workflow.</param>
/// <param name="TargetId">The queue or workflow.</param>
/// <param name="TargetExists">True when the queue or (not deleted) workflow exists in the tenant.</param>
/// <param name="TargetProjectId">The target's project (null for a shared queue).</param>
public sealed record DispatchTarget(string Status, Guid ProjectId, string TargetKind, Guid TargetId, bool TargetExists, Guid? TargetProjectId);

/// <summary>The dispatcher's store.</summary>
public interface IIntakeDispatchStore
{
    /// <summary>Lists Stored messages, oldest first.</summary>
    Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken);

    /// <summary>Re-reads the intake's target.</summary>
    Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>In ONE transaction: insert (or find) the queue item with the reference and move the message to Delivered. Null when the message is no longer Stored.</summary>
    Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, CancellationToken cancellationToken);

    /// <summary>Moves the message to Delivered with the run id; false when it is no longer Stored.</summary>
    Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken);

    /// <summary>Moves the message to Failed with a reason and pauses its intake.</summary>
    Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken);
}

/// <summary>Starts a run for a message, idempotently (key email:&lt;MessageId&gt;).</summary>
public interface IIntakeRunStarter
{
    /// <summary>Starts (or finds) the run.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="payloadJson">The run input.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The run id.</returns>
    /// <exception cref="IntakeDispatchException">With a reason code when the run cannot start.</exception>
    Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, CancellationToken cancellationToken);
}

/// <summary>Checks the dispatcher account's service permissions in the database (per message).</summary>
public interface IIntakeServicePermission
{
    /// <summary>True when the email-intake account is active and holds the code for the tenant.</summary>
    Task<bool> HasAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken);
}

/// <summary>A dispatch failure with a reason code.</summary>
public sealed class IntakeDispatchException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The reason code.</param>
    public IntakeDispatchException(string code)
        : base("Dispatch failed: " + code) => Code = code;

    /// <summary>The code.</summary>
    public string Code { get; }
}

/// <summary>Dispatches Stored messages.</summary>
public sealed class IntakeDispatcherService
{
    /// <summary>The queue permission of the dispatcher account.</summary>
    public const string QueuePermission = "svc.queues.add-for-intake";

    /// <summary>The run permission of the dispatcher account.</summary>
    public const string RunPermission = "svc.runs.start-for-intake";

    /// <summary>The reason when the workflow has no promoted version.</summary>
    public const string NoPromotedVersion = "NO_PROMOTED_VERSION";

    private readonly IIntakeDispatchStore _store;
    private readonly IIntakeRunStarter _runs;
    private readonly IIntakeServicePermission _permissions;
    private readonly IIntakeAudit _audit;
    private readonly ILogger<IntakeDispatcherService> _logger;

    /// <summary>Creates the service.</summary>
    public IntakeDispatcherService(IIntakeDispatchStore store, IIntakeRunStarter runs, IIntakeServicePermission permissions, IIntakeAudit audit, ILogger<IntakeDispatcherService> logger)
    {
        _store = store;
        _runs = runs;
        _permissions = permissions;
        _audit = audit;
        _logger = logger;
    }

    /// <summary>The queue item reference of a message.</summary>
    /// <param name="messageId">The message.</param>
    /// <returns>email:&lt;MessageId&gt;.</returns>
    public static string Reference(Guid messageId) => "email:" + messageId.ToString("D");

    /// <summary>Dispatches up to <paramref name="take"/> Stored messages.</summary>
    /// <param name="take">The batch size.</param>
    /// <param name="leaseStillHeld">Re-checks the dispatcher lease before each message.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number delivered.</returns>
    /// <remarks>
    /// Steps per message:
    /// 1. Lease check (lost: stop). Re-read the target; intake missing or not Running: leave the message Stored.
    /// 2. Permission of the account for the target kind (revoked: Failed PERMISSION_REVOKED, intake paused).
    /// 3. Target exists (else TARGET_GONE) and is in the intake's project (else TARGET_PROJECT_MISMATCH).
    /// 4. Queue: deliver in one transaction. Workflow: start idempotently, then mark Delivered. A start refusal: Failed with its code.
    /// 5. Audit intake.message.delivered (Granted with the item or run, or Error with the code).
    /// </remarks>
    public async Task<int> DispatchOnceAsync(int take, Func<CancellationToken, Task<bool>> leaseStillHeld, CancellationToken cancellationToken)
    {
        var delivered = 0;
        foreach (var candidate in await _store.ListStoredAsync(take, cancellationToken).ConfigureAwait(false))
        {
            if (!await leaseStillHeld(cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            var target = await _store.GetTargetAsync(candidate.TenantId, candidate.IntakeId, cancellationToken).ConfigureAwait(false);
            if (target is null || target.Status != IntakeStatuses.Running)
            {
                continue;
            }

            var isQueue = target.TargetKind == IntakeTargetKinds.Queue;
            string? failure = null;
            if (!await _permissions.HasAsync(candidate.TenantId, isQueue ? QueuePermission : RunPermission, cancellationToken).ConfigureAwait(false))
            {
                failure = IntakeReasonCodes.PermissionRevoked;
            }
            else if (!target.TargetExists)
            {
                failure = IntakeReasonCodes.TargetGone;
            }
            else if (target.TargetProjectId != target.ProjectId)
            {
                failure = IntakeReasonCodes.TargetProjectMismatch;
            }

            Guid? queueItemId = null;
            Guid? runId = null;
            if (failure is null)
            {
                try
                {
                    if (isQueue)
                    {
                        queueItemId = await _store.DeliverToQueueAsync(candidate.MessageId, target.TargetId, Reference(candidate.MessageId), candidate.PayloadJson, cancellationToken).ConfigureAwait(false);
                        if (queueItemId is null)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        runId = await _runs.StartAsync(candidate.TenantId, target.TargetId, candidate.MessageId, candidate.PayloadJson, cancellationToken).ConfigureAwait(false);
                        if (!await _store.MarkDeliveredRunAsync(candidate.MessageId, runId.Value, cancellationToken).ConfigureAwait(false))
                        {
                            continue;
                        }
                    }
                }
                catch (IntakeDispatchException ex)
                {
                    failure = ex.Code;
                }
            }

            if (failure is not null)
            {
                await _store.MarkFailedAndPauseAsync(candidate.MessageId, candidate.TenantId, candidate.IntakeId, failure, cancellationToken).ConfigureAwait(false);
                _logger.LogWarning("Intake {IntakeId}: message {MessageId} could not be delivered ({Reason}); the intake is paused.", candidate.IntakeId, candidate.MessageId, failure);
                await _audit.WriteAsync(new IntakeAuditRecord(IntakeAuditEvents.MessageDelivered, candidate.TenantId, target.ProjectId, IntakeAuditEvents.Error, failure, new Dictionary<string, object?> { ["intakeId"] = candidate.IntakeId, ["messageId"] = candidate.MessageId }), required: false, cancellationToken).ConfigureAwait(false);
                await _audit.WriteAsync(new IntakeAuditRecord(IntakeAuditEvents.Paused, candidate.TenantId, target.ProjectId, IntakeAuditEvents.Granted, failure, new Dictionary<string, object?> { ["intakeId"] = candidate.IntakeId, ["reason"] = failure }), required: false, cancellationToken).ConfigureAwait(false);
                continue;
            }

            delivered++;
            _logger.LogInformation("Intake {IntakeId}: message {MessageId} delivered as {Kind}.", candidate.IntakeId, candidate.MessageId, isQueue ? "queue item" : "run");
            await _audit.WriteAsync(
                new IntakeAuditRecord(IntakeAuditEvents.MessageDelivered, candidate.TenantId, target.ProjectId, IntakeAuditEvents.Granted, null, new Dictionary<string, object?>
                {
                    ["intakeId"] = candidate.IntakeId,
                    ["messageId"] = candidate.MessageId,
                    ["queueItemId"] = queueItemId,
                    ["runId"] = runId,
                }),
                required: false,
                cancellationToken).ConfigureAwait(false);
        }

        return delivered;
    }
}
