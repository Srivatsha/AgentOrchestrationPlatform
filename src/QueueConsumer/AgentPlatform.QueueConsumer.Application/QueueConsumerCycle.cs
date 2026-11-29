// File: QueueConsumerCycle.cs
// One cycle of the queue worker (build-queue-consumer). The hosted service (Infrastructure) calls RunCycleAsync on a timer while it holds the SQL lease; everything the cycle
// does is here, against ports, so it is tested without a host. A cycle does four things, in this order:
//   1. OUTCOMES   one set-based read joins InProgress items to the terminal run status the Runner recorded; each is completed or failed (pre-start condition C3). Done first so the
//                 slots of finished runs are free for step 4. No per-item polling: a run that has not finished is simply not in the result.
//   2. ENGINE     runs that stayed active for a long time (and were not asked about recently) are checked against the orchestration engine: a final status the Runner never recorded
//                 is recorded, and a run that never reached the engine is failed, so its item can be retried (C1, "a run whose orchestration is gone").
//   3. SWEEP      the stale-claim recovery (IQueueStaleClaimRecovery), which skips any claim that already has a run (a run paused on an approval for hours is alive; C1).
//   4. CLAIM      for every enabled Queue trigger: re-validate the target (same tenant and project; C6), take the lower of the trigger's limit and the tenant ceiling, and claim items
//                 within the limit atomically with the count (C8). Each claimed item: reserve the item-to-run link with a pre-assigned run id, then start the run through the ONE start
//                 seam (quota guard and promoted-version rule apply), with the item as the run input. A quota or promotion refusal gives the claim back WITHOUT consuming a retry.
// Crash safety: the link is written before the run starts and the start is idempotent per (item, attempt), so a crash at any point leaves either nothing (the sweep requeues) or a
// link to a run that is followed to its end; an item is never processed by two runs at once. Nothing here logs an item payload or an error text; ids and counts only.

namespace AgentPlatform.QueueConsumer.Application;

using Microsoft.Extensions.Logging;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>The work of one queue worker cycle.</summary>
public sealed class QueueConsumerCycle
{
    private readonly IQueueTriggerSource _triggers;
    private readonly IQueueConsumerScope _scope;
    private readonly IQueueRunLinkStore _links;
    private readonly IQueueStaleClaimRecovery _recovery;
    private readonly IQueueTriggerTargets _targets;
    private readonly ITriggeredRunStarter _starter;
    private readonly IRunEngineRecovery _engine;
    private readonly IQueueConsumerAudit _audit;
    private readonly Func<string, string>? _redact;
    private readonly Func<string, string>? _redactData;
    private readonly IQueueItemRunStartHook? _startHook;
    private readonly IQueueRunFactsReader? _facts;
    private readonly IQueueItemHistoryStore? _history;
    private readonly TimeProvider _time;
    private readonly QueueConsumerOptions _options;
    private readonly ILogger<QueueConsumerCycle> _logger;

    /// <summary>Creates the cycle over its ports.</summary>
    /// <param name="triggers">Enabled Queue triggers.</param>
    /// <param name="scope">Runs queue operations as the consumer inside one tenant.</param>
    /// <param name="links">The item-to-run link store.</param>
    /// <param name="recovery">The stale-claim sweep.</param>
    /// <param name="targets">Queue target and tenant ceiling lookups.</param>
    /// <param name="starter">The one start-run seam.</param>
    /// <param name="engine">Engine recovery of long-active runs.</param>
    /// <param name="audit">Item event audit.</param>
    /// <param name="time">The clock.</param>
    /// <param name="options">Limits and intervals.</param>
    /// <param name="logger">Operational log (ids and counts only).</param>
    /// <param name="redactionFilter">The shared run-text redaction filter, when the host has one.</param>
    /// <param name="startHook">The host's pre-dispatch hook (email attachment grant); null when the host has none.</param>
    /// <param name="facts">Reads the version and approvals of a run for the item's attempts history (build-queue-dispatch); null in a host without it (no history is written).</param>
    /// <param name="history">Writes the item's AttemptsData; null in a host without it.</param>
    /// <param name="dataRedactor">The secrets-only redactor for item data (result and reporting fields; emails kept); null falls back to the full filter.</param>
    public QueueConsumerCycle(
        IQueueTriggerSource triggers,
        IQueueConsumerScope scope,
        IQueueRunLinkStore links,
        IQueueStaleClaimRecovery recovery,
        IQueueTriggerTargets targets,
        ITriggeredRunStarter starter,
        IRunEngineRecovery engine,
        IQueueConsumerAudit audit,
        TimeProvider time,
        QueueConsumerOptions options,
        ILogger<QueueConsumerCycle> logger,
        IRunTextRedactionFilter? redactionFilter = null,
        IQueueItemRunStartHook? startHook = null,
        IQueueRunFactsReader? facts = null,
        IQueueItemHistoryStore? history = null,
        IQueueTextRedactor? dataRedactor = null)
    {
        _facts = facts;
        _history = history;
        _startHook = startHook;
        _triggers = triggers;
        _scope = scope;
        _links = links;
        _recovery = recovery;
        _targets = targets;
        _starter = starter;
        _engine = engine;
        _audit = audit;
        _time = time;
        _options = options;
        _logger = logger;
        _redact = redactionFilter is null ? null : redactionFilter.Redact;
        _redactData = dataRedactor is null ? null : dataRedactor.Redact;
    }

    /// <summary>Runs one full cycle. Each step is isolated: a failure in one is logged and the next still runs.</summary>
    /// <param name="cancellationToken">Cancelled on shutdown or lease loss.</param>
    /// <returns>A task that completes when the cycle is done.</returns>
    public async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        await GuardedAsync("outcome reconcile", () => ReconcileOutcomesAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        await GuardedAsync("engine recovery", () => RecoverActiveRunsAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        await GuardedAsync("stale claim sweep", () => SweepStaleClaimsAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        await GuardedAsync("claim and start", () => ClaimAndStartAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs one step, logging (not propagating) anything but cancellation.</summary>
    private async Task GuardedAsync(string step, Func<Task> work, CancellationToken cancellationToken)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError("Queue consumer step '{Step}' failed ({FailureType}); the next step and the next cycle still run.", step, ex.GetType().Name);
        }
    }

    /// <summary>Step 1: writes finished runs back to their items.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the finished runs of InProgress items in ONE query (bounded by MaxOutcomesPerCycle).
    /// 2. Map each to Successful or Failed (QueueOutcomeMapper), then, inside the item's own tenant, call CompleteClaimAsync (with the new-shape OutputData) or FailClaimAsync (with OutputData,
    ///    and NO retry for a Business failure or a cancel) with the trigger as the consumer id. Both are claim-guarded.
    /// 3. Only after that guarded update succeeded, complete the attempt in the item's AttemptsData (best effort and idempotent by run id, see RecordAttemptEndAsync). A stale claim records nothing.
    /// 4. After a failure read the item's status (New = retried, Failed = out of retries) for the audit row; audit Succeeded or Failed.
    /// 5. A claim that is no longer ours (another worker or a manual action resolved the item) is skipped quietly; the next query no longer returns it.
    /// </remarks>
    private async Task ReconcileOutcomesAsync(CancellationToken cancellationToken)
    {
        var finished = await _links.ListFinishedAsync(_options.MaxOutcomesPerCycle, cancellationToken).ConfigureAwait(false);
        foreach (var run in finished)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = QueueOutcomeMapper.Map(run, _redact, _redactData);
            try
            {
                var (applied, willRetry) = await _scope.RunAsync(run.TenantId, async services =>
                {
                    if (outcome.Succeeded)
                    {
                        var completed = await services.Operations.CompleteClaimAsync(run.ItemId, run.TriggerId, run.ClaimedAtUtc, outcome.OutputJson).ConfigureAwait(false);
                        return (completed, (bool?)null);
                    }

                    var failed = await services.Operations.FailClaimAsync(run.ItemId, run.TriggerId, run.ClaimedAtUtc, outcome.FailureMessage!, outcome.AllowRetry, outcome.OutputJson).ConfigureAwait(false);
                    if (!failed)
                    {
                        return (false, (bool?)null);
                    }

                    var status = await services.Operations.GetItemStatusAsync(run.ItemId).ConfigureAwait(false);
                    return (true, (bool?)(status == QueueItemStatus.New));
                }, cancellationToken).ConfigureAwait(false);

                if (!applied)
                {
                    _logger.LogInformation("Queue item {ItemId} no longer carries the claim of run {RunId}; its outcome was not written (stale claim).", run.ItemId, run.RunId);
                    continue;
                }

                await RecordAttemptEndAsync(run, outcome, cancellationToken).ConfigureAwait(false);
                await _audit.RecordAsync(
                    new QueueItemAuditRecord(
                        outcome.Succeeded ? QueueItemEvent.Succeeded : QueueItemEvent.Failed,
                        run.TenantId, run.ProjectId, run.QueueId, run.ItemId, run.TriggerId, run.WorkflowId, run.RunId, run.Attempt, willRetry, null, null),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is QueueItemClaimMismatchException or QueueItemNotFoundException)
            {
                _logger.LogInformation("Queue item {ItemId} was already resolved; its run {RunId} outcome was not applied again.", run.ItemId, run.RunId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Could not write the outcome of run {RunId} to queue item {ItemId} ({FailureType}); it is retried next cycle.", run.RunId, run.ItemId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Step 2: asks the engine about long-active runs and finalises the ones it cannot record itself.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Pick links of the current claim whose run is not terminal, older than RunCheckAfter and not checked within RunRecheckInterval (bounded by MaxEngineChecksPerCycle).
    /// 2. Ask IRunEngineRecovery: a final status is recorded for a run the engine ended; a run still going (including Paused on an approval) is left alone.
    /// 3. A run the engine has no instance for, still Queued or Dispatched, never started: fail it with a fixed Transient error so the outcome step retries the item.
    /// 4. Mark the run checked so it is not asked again until the re-check interval has passed.
    /// </remarks>
    private async Task RecoverActiveRunsAsync(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var candidates = await _links.ListActiveRunsToCheckAsync(now - _options.RunCheckAfter, now - _options.RunRecheckInterval, _options.MaxEngineChecksPerCycle, cancellationToken).ConfigureAwait(false);
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var result = await _engine.TryFinalizeAsync(candidate.RunId, candidate.TenantId, candidate.StoredStatus, cancellationToken).ConfigureAwait(false);
                if (result == EngineRecoveryOutcome.NoEngineInstance
                    && candidate.StoredStatus is "Queued" or "Dispatched")
                {
                    var changed = await _links.FailUndispatchedRunAsync(candidate.RunId, "Transient", QueueOutcomeMapper.UndispatchedDetail, cancellationToken).ConfigureAwait(false);
                    _logger.LogWarning("Run {RunId} never reached the orchestration engine; recorded Failed so its queue item can be retried (changed: {Changed}).", candidate.RunId, changed);
                }

                await _links.MarkCheckedAsync(candidate.RunId, now, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Could not check run {RunId} against the engine ({FailureType}); it is looked at again later.", candidate.RunId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Step 3: recovers stale claims that have no live run and audits each recovered item.</summary>
    private async Task SweepStaleClaimsAsync(CancellationToken cancellationToken)
    {
        var recovered = await _recovery.RecoverAsync(_options.StaleClaimThreshold).ConfigureAwait(false);
        foreach (var item in recovered)
        {
            _logger.LogWarning("Queue item {ItemId} had a stale claim with no run; recovered as {NewStatus}.", item.ItemId, item.NewStatus);
            await _audit.RecordAsync(
                new QueueItemAuditRecord(QueueItemEvent.Recovered, item.TenantId, item.ProjectId, item.QueueId, item.ItemId, null, null, null, null, null, null, item.NewStatus.ToString()),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Step 4: claims and starts items for every enabled Queue trigger.</summary>
    private async Task ClaimAndStartAsync(CancellationToken cancellationToken)
    {
        var triggers = await _triggers.ListEnabledAsync(cancellationToken).ConfigureAwait(false);
        var quotaBlockedTenants = new HashSet<Guid>();
        foreach (var trigger in triggers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (quotaBlockedTenants.Contains(trigger.TenantId))
            {
                continue;
            }

            try
            {
                if (await ServeTriggerAsync(trigger, quotaBlockedTenants, cancellationToken).ConfigureAwait(false) == TriggerStop.ConsumerDenied)
                {
                    return;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Queue trigger {TriggerId} failed this cycle ({FailureType}); other triggers still run.", trigger.TriggerId, ex.GetType().Name);
            }
        }
    }

    /// <summary>Why serving a trigger stopped early.</summary>
    private enum TriggerStop
    {
        /// <summary>Nothing more to do for this trigger this cycle.</summary>
        Done,

        /// <summary>The consumer service account is not allowed to consume: stop the whole cycle.</summary>
        ConsumerDenied,
    }

    /// <summary>Serves one Queue trigger for this cycle.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse the configuration (an invalid one is skipped with a warning). Re-validate the target: the queue must exist in the workflow's tenant AND project, else claim nothing and audit a deferral.
    /// 2. The limit is the lower of the trigger's own and the tenant's current ceiling.
    /// 3. Claim within the limit, one item at a time (up to MaxStartsPerTriggerPerCycle), starting a run for each; stop when nothing is claimable, the limit is reached, or a refusal says stop.
    /// </remarks>
    private async Task<TriggerStop> ServeTriggerAsync(QueueTriggerInfo trigger, ISet<Guid> quotaBlockedTenants, CancellationToken cancellationToken)
    {
        if (!QueueTriggerConfig.TryParse(trigger.ConfigJson, out var config))
        {
            _logger.LogWarning("Queue trigger {TriggerId} has an invalid configuration; nothing is claimed.", trigger.TriggerId);
            return TriggerStop.Done;
        }

        var queue = await _targets.FindQueueAsync(trigger.TenantId, config.QueueId, cancellationToken).ConfigureAwait(false);
        if (queue is null || queue.ProjectId != trigger.ProjectId)
        {
            _logger.LogWarning("Queue trigger {TriggerId}: its queue is not a queue of the workflow's tenant and project; nothing is claimed.", trigger.TriggerId);
            await _audit.RecordAsync(
                new QueueItemAuditRecord(QueueItemEvent.Deferred, trigger.TenantId, trigger.ProjectId, config.QueueId, null, trigger.TriggerId, trigger.WorkflowId, null, null, null, "TARGET_INVALID", null),
                cancellationToken).ConfigureAwait(false);
            return TriggerStop.Done;
        }

        var ceiling = await _targets.GetConcurrencyCeilingAsync(trigger.TenantId, cancellationToken).ConfigureAwait(false);
        var limit = Math.Max(1, Math.Min(config.MaxConcurrency, ceiling));

        for (var started = 0; started < _options.MaxStartsPerTriggerPerCycle; started++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            QueueItem? item;
            try
            {
                item = await _scope.RunAsync(
                    trigger.TenantId,
                    services => services.Operations.ClaimNextWithinLimitAsync(config.QueueId, trigger.TriggerId, trigger.TenantId, limit),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (QueueAuthorizationException)
            {
                _logger.LogError("The queue-consumer service account is not allowed to consume (svc.queues.consume missing or the account is inactive); no queue item is claimed.");
                await _audit.RecordAsync(
                    new QueueItemAuditRecord(QueueItemEvent.Deferred, trigger.TenantId, trigger.ProjectId, config.QueueId, null, trigger.TriggerId, trigger.WorkflowId, null, null, null, "CONSUMER_DENIED", null),
                    cancellationToken).ConfigureAwait(false);
                return TriggerStop.ConsumerDenied;
            }

            if (item is null)
            {
                return TriggerStop.Done;
            }

            if (!await StartItemAsync(trigger, config, item, quotaBlockedTenants, cancellationToken).ConfigureAwait(false))
            {
                return TriggerStop.Done;
            }
        }

        return TriggerStop.Done;
    }

    /// <summary>Starts the run for one claimed item.</summary>
    /// <returns>True to keep claiming for this trigger; false to stop for this trigger this cycle.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Reserve the item-to-run link with a pre-assigned run id (zero means the claim was lost: skip). The attempt number comes back.
    /// 2. Build the run input from the item (payload as data; over-size is refused: the link is dropped and the item is failed with a fixed message).
    /// 3. Start through the one seam with the deterministic key (item, attempt) and the reserved run id; audit RunStarted with the LINK's reserved run id (a different id from the seam, as after an
    ///    already-started answer, is logged, never audited as if it were the link's).
    /// 4. Quota full: drop the unstarted link, give the claim back without a retry, audit a deferral, block the tenant for this cycle. Not promoted or denied: same release, stop this trigger.
    /// 5. Any other failure: leave the claim and the link as they are; the stale-claim sweep (no run row) or the engine recovery (a run row) resolves it, so nothing is started twice.
    /// </remarks>
    private async Task<bool> StartItemAsync(QueueTriggerInfo trigger, QueueTriggerConfig config, QueueItem item, ISet<Guid> quotaBlockedTenants, CancellationToken cancellationToken)
    {
        var runId = Guid.NewGuid();
        var claimedAt = item.StartedAt.UtcDateTime;
        var attempt = await _links.ReserveAttemptAsync(item.ItemId, trigger.TriggerId, claimedAt, runId, cancellationToken).ConfigureAwait(false);
        if (attempt == 0)
        {
            _logger.LogWarning("Queue item {ItemId} was no longer claimed by trigger {TriggerId} when its run was about to start; skipped.", item.ItemId, trigger.TriggerId);
            return true;
        }

        if (!QueueRunInput.TryBuild(item, attempt, _options.MaxPayloadBytes, out var input))
        {
            await _links.DiscardUnstartedAsync(runId, cancellationToken).ConfigureAwait(false);
            await FailItemAsync(trigger, config, item, attempt, "PAYLOAD_TOO_LARGE", $"{QueueRunInput.PayloadTooLargeMessage} [attempt {attempt}]", cancellationToken).ConfigureAwait(false);
            return true;
        }

        try
        {
            var result = await _starter.StartAsync(
                new TriggeredRunStart(
                    trigger.TenantId,
                    trigger.WorkflowId,
                    trigger.TriggerId,
                    input,
                    $"queue-item-{item.ItemId:N}-{attempt}",
                    new TriggeredRunActor(QueueConsumerAccount.Id, QueueConsumerAccount.ClientId),
                    runId,
                    _startHook?.ForItem(new QueueItemRunContext(trigger.TenantId, trigger.ProjectId, config.QueueId, item.ItemId, trigger.TriggerId, trigger.WorkflowId, attempt))),
                cancellationToken).ConfigureAwait(false);

            if (result.RunId != runId)
            {
                // An earlier attempt of the same occurrence started a different run than the id reserved now: the link names the reserved id, so audit that one and say so.
                _logger.LogWarning("Queue item {ItemId} attempt {Attempt}: the start seam answered run {SeamRunId} (already started: {AlreadyStarted}) but the link reserved {LinkRunId}; the link's run id is audited.", item.ItemId, attempt, result.RunId, result.AlreadyStarted, runId);
            }

            await RecordClaimAsync(trigger.TenantId, item, attempt, runId, claimedAt, cancellationToken).ConfigureAwait(false);

            await _audit.RecordAsync(
                new QueueItemAuditRecord(QueueItemEvent.RunStarted, trigger.TenantId, trigger.ProjectId, config.QueueId, item.ItemId, trigger.TriggerId, trigger.WorkflowId, runId, attempt, null, null, null),
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (RunPreDispatchRefusedException refused)
        {
            // The pre-dispatch step (the email attachment grant) refused: the start path cancelled the unstarted run, so fail the item with the fixed code (a retry gets a new run and its own grant).
            if (await RunStillQueuedAsync(item, runId, attempt, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            await FailItemAsync(trigger, config, item, attempt, refused.ReasonCode, $"The run could not be prepared ({refused.ReasonCode}). [attempt {attempt}]", cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Queue item {ItemId} attempt {Attempt}: the run was not started because its pre-dispatch step refused ({ReasonCode}).", item.ItemId, attempt, refused.ReasonCode);
            return true;
        }
        catch (RunPreDispatchDeferredException deferred)
        {
            if (await RunStillQueuedAsync(item, runId, attempt, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            await DeferAsync(trigger, config, item, runId, attempt, deferred.ReasonCode, cancellationToken).ConfigureAwait(false);
            _logger.LogError("Queue item {ItemId} attempt {Attempt}: the run was not started because its pre-dispatch step could not complete ({ReasonCode}); the claim was given back without a retry.", item.ItemId, attempt, deferred.ReasonCode);
            return false;
        }
        catch (RunQuotaExceededException)
        {
            await DeferAsync(trigger, config, item, runId, attempt, "QUOTA_EXCEEDED", cancellationToken).ConfigureAwait(false);
            quotaBlockedTenants.Add(trigger.TenantId);
            _logger.LogWarning("Tenant {TenantId} is at its active-run quota; queue item {ItemId} was given back without a retry and claiming stops for this tenant this cycle.", trigger.TenantId, item.ItemId);
            return false;
        }
        catch (WorkflowNotPromotedException)
        {
            await DeferAsync(trigger, config, item, runId, attempt, "NOT_PROMOTED", cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Workflow {WorkflowId} has no promoted version for this environment; queue item {ItemId} was given back without a retry (trigger {TriggerId}).", trigger.WorkflowId, item.ItemId, trigger.TriggerId);
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            await DeferAsync(trigger, config, item, runId, attempt, "CONSUMER_DENIED", cancellationToken).ConfigureAwait(false);
            _logger.LogError("The start of queue item {ItemId} was refused for trigger {TriggerId} (permission or trigger check); it was given back without a retry.", item.ItemId, trigger.TriggerId);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Starting the run for queue item {ItemId} failed ({FailureType}); the claim and link stay, and the sweep or the engine recovery resolves them.", item.ItemId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Writes the claim entry of an attempt into the item's AttemptsData (n, runId, workflowVersionId, claimedAt). Best effort: a failure is logged and never stops the run or the item.</summary>
    /// <param name="tenantId">The queue's tenant.</param>
    /// <param name="item">The claimed item.</param>
    /// <param name="attempt">The attempt number.</param>
    /// <param name="runId">The run reserved for this attempt.</param>
    /// <param name="claimedAt">The claim time.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the write was attempted.</returns>
    /// <remarks>Steps: skip when the host has no history store; read the run's pinned version (the run row exists after the start); add the entry under the item's row lock.</remarks>
    private async Task RecordClaimAsync(Guid tenantId, QueueItem item, int attempt, Guid runId, DateTime claimedAt, CancellationToken cancellationToken)
    {
        if (_history is null)
        {
            return;
        }

        try
        {
            Guid? version = _facts is null ? null : (await _facts.ReadAsync(tenantId, runId, cancellationToken).ConfigureAwait(false))?.WorkflowVersionId;
            await _history.UpdateAsync(tenantId, item.ItemId, (current, created) => QueueAttemptsDocument.AddClaim(current, created, attempt, runId, version, claimedAt), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The attempts history of queue item {ItemId} could not record the claim of run {RunId} ({FailureType}); the run and the item are not affected.", item.ItemId, runId, ex.GetType().Name);
        }
    }

    /// <summary>Completes the attempt entry of a finished run in the item's AttemptsData and recalculates its summary. Best effort: a failure is logged and the outcome is still written to the item.</summary>
    /// <param name="run">The finished run.</param>
    /// <param name="outcome">What the run meant for the item.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the write was attempted.</returns>
    /// <remarks>
    /// Steps:
    /// 0. Called only after the claim-guarded CompleteClaim or FailClaim succeeded, so a stale claim never records an ended attempt. Idempotent by run id (CompleteAttempt replaces the entry of the same run).
    /// 1. Skip when the host has no history store. Read the run's facts (version, approvals); a missing run row leaves them empty.
    /// 2. Build the end record: ended now (or at the run's completion), outcome, category, reason code, plain message (already redacted, cut at 500), last step, approvals {count, waitSeconds}.
    /// 3. Complete the entry under the item's row lock; the document keeps itself within 16 KB (QueueAttemptsDocument).
    /// </remarks>
    private async Task RecordAttemptEndAsync(FinishedItemRun run, QueueOutcome outcome, CancellationToken cancellationToken)
    {
        if (_history is null)
        {
            return;
        }

        try
        {
            var facts = _facts is null ? null : await _facts.ReadAsync(run.TenantId, run.RunId, cancellationToken).ConfigureAwait(false);
            var ended = facts?.CompletedAtUtc ?? _time.GetUtcNow().UtcDateTime;
            var end = new QueueAttemptEnd(
                run.RunId, facts?.WorkflowVersionId, run.ClaimedAtUtc, ended, outcome.Kind.ToString(), outcome.Category, outcome.ReasonCode, outcome.ErrorMessage, outcome.LastStep,
                facts?.ApprovalCount ?? 0, facts?.ApprovalWaitSeconds ?? 0);
            await _history.UpdateAsync(run.TenantId, run.ItemId, (current, created) => QueueAttemptsDocument.CompleteAttempt(current, created, run.Attempt, end), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The attempts history of queue item {ItemId} could not record the end of run {RunId} ({FailureType}); the outcome is still written to the item.", run.ItemId, run.RunId, ex.GetType().Name);
        }
    }

    /// <summary>Fails the claimed item with a fixed message and audits it with a fixed reason code.</summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="config">The trigger's queue configuration.</param>
    /// <param name="item">The claimed item.</param>
    /// <param name="attempt">The attempt number.</param>
    /// <param name="reasonCode">The fixed reason code.</param>
    /// <param name="message">The fixed message stored as the item's last error (no payload, no free text).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>A task that completes when the item is failed and audited.</returns>
    /// <remarks>Steps: fail the item through the consumer contract (it retries up to the queue's limit); read whether it went back to New; audit Failed with the reason code.</remarks>
    private async Task FailItemAsync(QueueTriggerInfo trigger, QueueTriggerConfig config, QueueItem item, int attempt, string reasonCode, string message, CancellationToken cancellationToken)
    {
        var claimedAt = item.StartedAt.UtcDateTime;
        var willRetry = await _scope.RunAsync(trigger.TenantId, async services =>
        {
            if (!await services.Operations.FailClaimAsync(item.ItemId, trigger.TriggerId, claimedAt, message).ConfigureAwait(false))
            {
                return (bool?)null;
            }

            return await services.Operations.GetItemStatusAsync(item.ItemId).ConfigureAwait(false) == QueueItemStatus.New;
        }, cancellationToken).ConfigureAwait(false);
        if (willRetry is null)
        {
            _logger.LogInformation("Queue item {ItemId} no longer carries this claim; its failure ({ReasonCode}) was not written (stale claim).", item.ItemId, reasonCode);
            return;
        }

        await _audit.RecordAsync(
            new QueueItemAuditRecord(QueueItemEvent.Failed, trigger.TenantId, trigger.ProjectId, config.QueueId, item.ItemId, trigger.TriggerId, trigger.WorkflowId, null, attempt, willRetry, reasonCode, null),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tells whether the run reserved for a claimed item is still Queued after its pre-dispatch step failed (the start path's cancel did not take).</summary>
    /// <param name="item">The claimed item.</param>
    /// <param name="runId">The reserved run id.</param>
    /// <param name="attempt">The attempt number.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>True when the run is still Queued: the caller must leave the claim and the link in place.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the link store whether the run row is still Queued. A Queued run holds a quota slot and nothing dispatches it, so releasing or failing the item now would orphan it.
    /// 2. Still Queued: log and return true. The claim and the link stay; the engine check (step 2 of the cycle) finds the Queued run with no engine instance after RunCheckAfter and fails it,
    ///    and the outcome step then retries the item.
    /// 3. Otherwise (Cancelled, or no row) return false and the caller releases or fails the item.
    /// </remarks>
    private async Task<bool> RunStillQueuedAsync(QueueItem item, Guid runId, int attempt, CancellationToken cancellationToken)
    {
        if (!await _links.IsRunStillQueuedAsync(runId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        _logger.LogError("Queue item {ItemId} attempt {Attempt}: the run {RunId} is still Queued after its pre-dispatch step failed (the cancel did not take); the claim and link stay and the engine check fails the undispatched run later.", item.ItemId, attempt, runId);
        return true;
    }

    /// <summary>Gives a claimed item back to New without a retry and audits the deferral.</summary>
    private async Task DeferAsync(QueueTriggerInfo trigger, QueueTriggerConfig config, QueueItem item, Guid runId, int attempt, string reason, CancellationToken cancellationToken)
    {
        await _links.DiscardUnstartedAsync(runId, cancellationToken).ConfigureAwait(false);
        var claimedAt = item.StartedAt.UtcDateTime;
        var released = await _scope.RunAsync(trigger.TenantId, services => services.Operations.ReleaseClaimAsync(item.ItemId, trigger.TriggerId, claimedAt), cancellationToken).ConfigureAwait(false);
        if (!released)
        {
            _logger.LogInformation("Queue item {ItemId} no longer carries this claim; its release ({Reason}) was not written (stale claim).", item.ItemId, reason);
            return;
        }

        await _audit.RecordAsync(
            new QueueItemAuditRecord(QueueItemEvent.Deferred, trigger.TenantId, trigger.ProjectId, config.QueueId, item.ItemId, trigger.TriggerId, trigger.WorkflowId, null, attempt, null, reason, null),
            cancellationToken).ConfigureAwait(false);
    }
}
