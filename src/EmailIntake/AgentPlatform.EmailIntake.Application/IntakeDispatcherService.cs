// File: IntakeDispatcherService.cs
// The Platform API's intake dispatcher (threat model 5.6; controls EI-C36, EI-C38, EI-C39, EI-C43; review fixes EI-R02, EI-R03, QA-B1): it turns Stored messages (the
// outbox in intake.Messages) into a queue item or a run, exactly once, acting as the registered service account email-intake for the message's tenant (derived from
// the row, never from input).
//   * The outbox lists only messages of RUNNING intakes whose backoff has passed (QA-B1): a stopped or paused intake's backlog never fills a batch.
//   * Every message: the intake must exist and be Running (otherwise the message waits); the account must STILL hold svc.queues.add-for-intake or
//     svc.runs.start-for-intake (checked per message, so revoking the permission stops intake at once: PERMISSION_REVOKED); the target queue or workflow is RE-READ
//     and must be in the intake's project (TARGET_GONE, TARGET_PROJECT_MISMATCH). Such a failure marks the message Failed, pauses the intake and is audited.
//   * Per-message isolation (EI-R02): any other failure of one message (a database error, a DTF timeout, an orphaned reservation) leaves THAT message Stored with an
//     exponential backoff (NextDispatchAt) and the pass moves on to the next message.
//   * Fairness across tenants (EI-R11): the outbox is listed round-robin by tenant (the first eligible message of every tenant, then the second, ...), so one
//     tenant's backlog never fills a batch while another tenant waits. A tenant at its run quota is a "wait": ALL of its Stored messages bound for a workflow are
//     deferred in ONE set-based update (no attempt counted), so its backlog leaves the outbox for the wait however large it is; its queue-bound messages still flow.
//   * Capacity before audit (EI-R13): for a new run the starter's capacity check runs BEFORE any audit record, so a waiting tenant writes no records while it waits.
//   * Audit around delivery: intake.message.delivery-attempted (Granted, REQUIRED) is written BEFORE the queue item or run is created, naming the id it will create
//     (the item and run ids are generated here); a failed write delivers nothing. intake.message.delivered Granted is written only once the message has really moved
//     to Delivered (EI-R13), naming the item or run. A failure after the attempt record writes intake.message.delivered Error with the code (best effort). A retry that
//     finds the item or run of an earlier attempt writes no second attempt record, only the delivered record when it completes the transition.
//   * Queue: one transaction inserts the queue item with Reference email:<MessageId> (the filtered unique index (QueueId, Reference) makes a retry return the existing
//     item) and moves the message to Delivered.
//   * Workflow: the run starter starts one run per message (UX_RunHistory_IntakeMessage makes a second run impossible, EI-R03); a run of the message that exists but
//     was never handed to the engine is claimed and dispatched by the starter (EI-R12) before the message moves to Delivered, so a message is never Delivered with a
//     run nobody will dispatch.
// The host service runs this under the SQL lease platformapi:intake-dispatcher (one dispatcher at a time; the transitions are fenced anyway).

using AgentPlatform.EmailIntake.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>A Stored message waiting for dispatch.</summary>
/// <param name="MessageId">The message.</param>
/// <param name="TenantId">The tenant.</param>
/// <param name="IntakeId">The intake.</param>
/// <param name="PayloadJson">The payload.</param>
/// <param name="DispatchAttempts">Failed dispatch attempts so far (drives the backoff).</param>
public sealed record DispatchCandidate(Guid MessageId, Guid TenantId, Guid IntakeId, string PayloadJson, int DispatchAttempts = 0);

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
    /// <summary>Lists Stored messages of Running intakes whose backoff has passed, fair across tenants (EI-R11): round-robin by tenant, each tenant oldest first.</summary>
    /// <param name="take">The batch size.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The batch.</returns>
    Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken);

    /// <summary>Re-reads the intake's target.</summary>
    Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken);

    /// <summary>The queue item that already carries the reference, or null.</summary>
    Task<Guid?> FindQueueItemAsync(Guid queueId, string reference, CancellationToken cancellationToken);

    /// <summary>In ONE transaction: insert (with <paramref name="newItemId"/>) or find the queue item with the reference and move the message to Delivered. Null when the message is no longer Stored.</summary>
    Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, Guid newItemId, CancellationToken cancellationToken);

    /// <summary>The run a message started (at most one: UX_RunHistory_IntakeMessage), or null.</summary>
    Task<Guid?> FindRunForMessageAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken);

    /// <summary>Moves the message to Delivered with the run id; false when it is no longer Stored.</summary>
    Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken);

    /// <summary>Moves the message to Failed with a reason and pauses its intake.</summary>
    Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken);

    /// <summary>Leaves a Stored message Stored and defers its next dispatch (EI-R02).</summary>
    /// <param name="messageId">The message.</param>
    /// <param name="delay">How long to wait.</param>
    /// <param name="countAttempt">True for a failure (increments DispatchAttempts); false for a wait (run quota).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task DeferAsync(Guid messageId, TimeSpan delay, bool countAttempt, CancellationToken cancellationToken);

    /// <summary>EI-R11: in ONE statement, defers every Stored message of the tenant whose intake targets a workflow (no attempt counted): the tenant is at its run
    /// quota, so none of them can start a run before the wait is over. Queue-bound messages are not touched.</summary>
    /// <param name="tenantId">The tenant (from the message row).</param>
    /// <param name="delay">How long to wait.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number of messages deferred.</returns>
    Task<int> DeferTenantRunsAsync(Guid tenantId, TimeSpan delay, CancellationToken cancellationToken);
}

/// <summary>Starts a run for a message, at most once per message.</summary>
public interface IIntakeRunStarter
{
    /// <summary>EI-R13: checks that the tenant can start a run now (its run quota), before anything is audited or written.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <exception cref="IntakeDispatchWaitException">When the tenant is at its run quota: the message waits.</exception>
    Task EnsureCapacityAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Starts (or finds) the run.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="messageId">The message.</param>
    /// <param name="payloadJson">The run input.</param>
    /// <param name="runId">The id the new run gets (already named in the delivery audit); an existing run of the message keeps its own id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The run id.</returns>
    /// <exception cref="IntakeDispatchException">With a reason code when the run can never start (the message fails).</exception>
    /// <exception cref="IntakeDispatchWaitException">When the run cannot start YET (the tenant's run quota): the message waits.</exception>
    Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, Guid runId, CancellationToken cancellationToken);
}

/// <summary>Checks the dispatcher account's service permissions in the database (per message).</summary>
public interface IIntakeServicePermission
{
    /// <summary>True when the email-intake account is active and holds the code for the tenant.</summary>
    Task<bool> HasAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken);
}

/// <summary>A dispatch failure with a reason code: the message fails and the intake pauses.</summary>
public sealed class IntakeDispatchException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The reason code.</param>
    public IntakeDispatchException(string code)
        : base("Dispatch failed: " + code) => Code = code;

    /// <summary>The code.</summary>
    public string Code { get; }
}

/// <summary>The message cannot be delivered yet (the tenant's run quota): it waits, nothing fails or pauses (EI-R02).</summary>
public sealed class IntakeDispatchWaitException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="code">The wait reason code.</param>
    public IntakeDispatchWaitException(string code)
        : base("Dispatch waits: " + code) => Code = code;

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

    /// <summary>The wait reason when the tenant is at its run quota.</summary>
    public const string RunQuotaWait = "RUN_QUOTA";

    /// <summary>The audit reason of a transient failure after the delivery record.</summary>
    public const string TransientFailure = "DISPATCH_RETRY";

    /// <summary>How long a message waits while its tenant is at the run quota.</summary>
    public static readonly TimeSpan QuotaWait = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan BackoffBase = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BackoffMax = TimeSpan.FromMinutes(15);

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

    /// <summary>The backoff after a failed attempt: 30 s doubled per earlier attempt, at most 15 minutes.</summary>
    /// <param name="attemptsSoFar">Failed attempts before this one.</param>
    /// <returns>The delay.</returns>
    public static TimeSpan Backoff(int attemptsSoFar) =>
        TimeSpan.FromSeconds(Math.Min(BackoffMax.TotalSeconds, BackoffBase.TotalSeconds * Math.Pow(2, Math.Clamp(attemptsSoFar, 0, 10))));

    /// <summary>Dispatches up to <paramref name="take"/> Stored messages.</summary>
    /// <param name="take">The batch size.</param>
    /// <param name="leaseStillHeld">Re-checks the dispatcher lease before each message.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The number delivered.</returns>
    /// <remarks>
    /// Steps:
    /// 1. List the batch (Running intakes only, backoff passed, round-robin by tenant: EI-R11).
    /// 2. Per message: lease check (lost: stop the pass).
    /// 3. Dispatch the message (DispatchOneAsync; a workflow-bound message of a tenant already found at its run quota in this pass is skipped there, it was deferred
    ///    with the tenant). A wait (run quota): defer ALL of the tenant's workflow-bound Stored messages in one update (no attempt counted) and remember the tenant
    ///    for the rest of the pass. Any other exception: defer with the backoff, counting the attempt, and continue with the next message (one message or one tenant
    ///    never stops the others).
    /// </remarks>
    public async Task<int> DispatchOnceAsync(int take, Func<CancellationToken, Task<bool>> leaseStillHeld, CancellationToken cancellationToken)
    {
        var delivered = 0;
        var waitingTenants = new HashSet<Guid>();
        foreach (var candidate in await _store.ListStoredAsync(take, cancellationToken).ConfigureAwait(false))
        {
            if (!await leaseStillHeld(cancellationToken).ConfigureAwait(false))
            {
                break;
            }

            try
            {
                if (await DispatchOneAsync(candidate, waitingTenants, cancellationToken).ConfigureAwait(false))
                {
                    delivered++;
                }
            }
            catch (IntakeDispatchWaitException ex)
            {
                waitingTenants.Add(candidate.TenantId);
                await DeferTenantQuietlyAsync(candidate, ex.Code, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var delay = Backoff(candidate.DispatchAttempts);
                _logger.LogWarning("Intake {IntakeId}: message {MessageId} dispatch attempt {Attempt} failed ({FailureType}); it stays Stored and is retried in {DelaySeconds} s.", candidate.IntakeId, candidate.MessageId, candidate.DispatchAttempts + 1, ex.GetType().Name, (int)delay.TotalSeconds);
                await DeferQuietlyAsync(candidate, delay, countAttempt: true, cancellationToken).ConfigureAwait(false);
            }
        }

        return delivered;
    }

    /// <summary>Dispatches one message.</summary>
    /// <param name="candidate">The message.</param>
    /// <param name="waitingTenants">Tenants found at their run quota earlier in this pass.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the message was delivered now.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Re-read the target; intake missing or not Running: leave the message Stored. A workflow-bound message of a tenant already waiting in this pass: skip it
    ///    (it was deferred with the tenant).
    /// 2. Permission of the account for the target kind (revoked: Failed PERMISSION_REVOKED, intake paused); target exists (else TARGET_GONE) and is in the intake's
    ///    project (else TARGET_PROJECT_MISMATCH).
    /// 3. Look for an item or run that already exists for the message (a crash after it was created). None and a workflow target: the starter's capacity check
    ///    (EI-R13) runs now, before any record, so a tenant at its run quota waits without writing anything.
    /// 4. No existing item or run: write intake.message.delivery-attempted Granted (required) naming the new id. Then deliver: queue in one transaction; workflow
    ///    through the run starter (which also finds an existing run and makes sure it was dispatched, EI-R12), then mark Delivered. A start refusal
    ///    (IntakeDispatchException): Failed with its code, intake paused, audited. A wait or any other failure after the attempt record: intake.message.delivered
    ///    Error with the code (best effort), then the exception goes to the caller (deferred).
    /// 5. The message moved to Delivered: intake.message.delivered Granted naming the item or run (best effort: the delivery has happened).
    /// </remarks>
    private async Task<bool> DispatchOneAsync(DispatchCandidate candidate, HashSet<Guid> waitingTenants, CancellationToken cancellationToken)
    {
        var target = await _store.GetTargetAsync(candidate.TenantId, candidate.IntakeId, cancellationToken).ConfigureAwait(false);
        if (target is null || target.Status != IntakeStatuses.Running)
        {
            return false;
        }

        var isQueue = target.TargetKind == IntakeTargetKinds.Queue;
        if (!isQueue && waitingTenants.Contains(candidate.TenantId))
        {
            return false;
        }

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

        if (failure is not null)
        {
            await FailAsync(candidate, target, failure, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var reference = Reference(candidate.MessageId);
        var existing = isQueue
            ? await _store.FindQueueItemAsync(target.TargetId, reference, cancellationToken).ConfigureAwait(false)
            : await _store.FindRunForMessageAsync(candidate.TenantId, candidate.MessageId, cancellationToken).ConfigureAwait(false);
        var newId = existing ?? Guid.NewGuid();
        if (existing is null && !isQueue)
        {
            await _runs.EnsureCapacityAsync(candidate.TenantId, cancellationToken).ConfigureAwait(false);
        }

        var audited = false;
        if (existing is null)
        {
            await _audit.WriteAsync(Record(IntakeAuditEvents.MessageDeliveryAttempted, candidate, target, IntakeAuditEvents.Granted, null, isQueue ? newId : null, isQueue ? null : newId), required: true, cancellationToken).ConfigureAwait(false);
            audited = true;
        }

        Guid? queueItemId = null;
        Guid? runId = null;
        try
        {
            if (isQueue)
            {
                queueItemId = await _store.DeliverToQueueAsync(candidate.MessageId, target.TargetId, reference, candidate.PayloadJson, newId, cancellationToken).ConfigureAwait(false);
                if (queueItemId is null)
                {
                    return false;
                }
            }
            else
            {
                runId = await _runs.StartAsync(candidate.TenantId, target.TargetId, candidate.MessageId, candidate.PayloadJson, newId, cancellationToken).ConfigureAwait(false);
                if (!await _store.MarkDeliveredRunAsync(candidate.MessageId, runId.Value, cancellationToken).ConfigureAwait(false))
                {
                    return false;
                }
            }
        }
        catch (IntakeDispatchException ex)
        {
            await FailAsync(candidate, target, ex.Code, cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (audited && ex is not OperationCanceledException)
        {
            var code = ex is IntakeDispatchWaitException wait ? wait.Code : TransientFailure;
            await _audit.WriteAsync(Record(IntakeAuditEvents.MessageDelivered, candidate, target, IntakeAuditEvents.Error, code, null, null), required: false, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await _audit.WriteAsync(Record(IntakeAuditEvents.MessageDelivered, candidate, target, IntakeAuditEvents.Granted, null, queueItemId, runId), required: false, CancellationToken.None).ConfigureAwait(false);
        _logger.LogInformation("Intake {IntakeId}: message {MessageId} delivered as {Kind}.", candidate.IntakeId, candidate.MessageId, isQueue ? "queue item" : "run");
        return true;
    }

    /// <summary>Marks the message Failed, pauses the intake and audits both (delivered Error, paused).</summary>
    private async Task FailAsync(DispatchCandidate candidate, DispatchTarget target, string failure, CancellationToken cancellationToken)
    {
        await _store.MarkFailedAndPauseAsync(candidate.MessageId, candidate.TenantId, candidate.IntakeId, failure, cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Intake {IntakeId}: message {MessageId} could not be delivered ({Reason}); the intake is paused.", candidate.IntakeId, candidate.MessageId, failure);
        await _audit.WriteAsync(Record(IntakeAuditEvents.MessageDelivered, candidate, target, IntakeAuditEvents.Error, failure, null, null), required: false, cancellationToken).ConfigureAwait(false);
        await _audit.WriteAsync(new IntakeAuditRecord(IntakeAuditEvents.Paused, candidate.TenantId, target.ProjectId, IntakeAuditEvents.Granted, failure, new Dictionary<string, object?> { ["intakeId"] = candidate.IntakeId, ["reason"] = failure }), required: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Defers a message; a failure to defer is logged (the message stays Stored and is simply listed again).</summary>
    private async Task DeferQuietlyAsync(DispatchCandidate candidate, TimeSpan delay, bool countAttempt, CancellationToken cancellationToken)
    {
        try
        {
            await _store.DeferAsync(candidate.MessageId, delay, countAttempt, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Intake {IntakeId}: deferring message {MessageId} failed ({FailureType}); it is listed again next pass.", candidate.IntakeId, candidate.MessageId, ex.GetType().Name);
        }
    }

    /// <summary>EI-R11: defers all of the waiting tenant's workflow-bound Stored messages in one update; a failure to defer is logged (they are listed again and the
    /// capacity check, which writes nothing, sends them back here).</summary>
    /// <param name="candidate">The message that found the tenant at its quota.</param>
    /// <param name="reason">The wait reason.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    private async Task DeferTenantQuietlyAsync(DispatchCandidate candidate, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var deferred = await _store.DeferTenantRunsAsync(candidate.TenantId, QuotaWait, cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Intake {IntakeId}: message {MessageId} waits ({Reason}); {Deferred} workflow-bound messages of the tenant wait {WaitSeconds} s.", candidate.IntakeId, candidate.MessageId, reason, deferred, (int)QuotaWait.TotalSeconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Intake {IntakeId}: deferring the tenant's messages after {Reason} failed ({FailureType}); they are listed again next pass.", candidate.IntakeId, reason, ex.GetType().Name);
        }
    }

    /// <summary>Builds an intake.message.delivery-attempted or intake.message.delivered record.</summary>
    private static IntakeAuditRecord Record(string eventType, DispatchCandidate candidate, DispatchTarget target, string outcome, string? reason, Guid? queueItemId, Guid? runId) => new(
        eventType, candidate.TenantId, target.ProjectId, outcome, reason, new Dictionary<string, object?>
        {
            ["intakeId"] = candidate.IntakeId,
            ["messageId"] = candidate.MessageId,
            ["queueItemId"] = queueItemId,
            ["runId"] = runId,
        });
}
