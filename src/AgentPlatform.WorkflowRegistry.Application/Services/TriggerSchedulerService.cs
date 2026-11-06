// File: TriggerSchedulerService.cs
// Use-case orchestration for ITriggerScheduler - depends on Domain and this component's own
// Application/Interfaces only, never a concrete Infrastructure type (EF Core, HTTP), per the
// Project structure convention's Application/Services rule. This is where the OCP guarantee
// ("the scheduler loop iterates registered triggers polymorphically and never grows a new case
// per trigger type") and the idempotency guarantee (this chunk's Definition of Done) both live.

using Microsoft.Extensions.Logging;

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Services;

/// <summary>Default <see cref="ITriggerScheduler"/> implementation, polymorphic over every
/// registered <see cref="ITrigger"/>.</summary>
public sealed class TriggerSchedulerService : ITriggerScheduler
{
    /// <summary>Every registered trigger, keyed by its <see cref="ITrigger.TriggerType"/> for O(1) dispatch.</summary>
    private readonly IReadOnlyDictionary<string, ITrigger> _triggersByType;

    /// <summary>The subset of registered triggers <see cref="RunPollingCycleAsync"/> polls - see <see cref="IPollableTrigger"/>.</summary>
    private readonly IReadOnlyList<IPollableTrigger> _pollableTriggers;

    /// <summary>Read access to persisted trigger configuration.</summary>
    private readonly ITriggerDefinitionRepository _triggerDefinitions;

    /// <summary>The durable idempotency guard against duplicate fires.</summary>
    private readonly ITriggerFireLedger _fireLedger;

    /// <summary>Starts a run once a trigger fires.</summary>
    private readonly IWorkflowRunTrigger _runTrigger;

    /// <summary>How far back each polling cycle looks for a due occurrence.</summary>
    private readonly TimeSpan _pollWindow;

    /// <summary>Source of the current time, injectable for deterministic tests.</summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>Logger for fault and idempotency-suppression diagnostics.</summary>
    private readonly ILogger<TriggerSchedulerService> _logger;

    /// <summary>
    /// Creates the scheduler over every registered <see cref="ITrigger"/> implementation.
    /// </summary>
    /// <param name="triggers">Every registered trigger kind, resolved via DI (OCP: a new trigger
    /// kind is added purely by registering one more implementation, never by editing this class).</param>
    /// <param name="triggerDefinitions">Read access to persisted trigger configuration.</param>
    /// <param name="fireLedger">The durable idempotency guard against duplicate fires.</param>
    /// <param name="runTrigger">The abstraction that actually starts a run once a trigger fires.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for fault and idempotency-suppression diagnostics.</param>
    /// <param name="pollWindow">How far back each polling cycle looks for a due occurrence -
    /// should be at least as long as the interval between calls to
    /// <see cref="RunPollingCycleAsync"/>, so no occurrence falls in the gap between two polls.</param>
    /// <exception cref="ArgumentException">Thrown when two registered triggers declare the same
    /// <see cref="ITrigger.TriggerType"/> - that ambiguity would make dispatch undefined.</exception>
    public TriggerSchedulerService(
        IEnumerable<ITrigger> triggers,
        ITriggerDefinitionRepository triggerDefinitions,
        ITriggerFireLedger fireLedger,
        IWorkflowRunTrigger runTrigger,
        TimeProvider timeProvider,
        ILogger<TriggerSchedulerService> logger,
        TimeSpan? pollWindow = null)
    {
        var triggerList = triggers.ToList();
        var byType = new Dictionary<string, ITrigger>(StringComparer.OrdinalIgnoreCase);
        foreach (var trigger in triggerList)
        {
            if (!byType.TryAdd(trigger.TriggerType, trigger))
            {
                throw new ArgumentException($"More than one ITrigger is registered for TriggerType '{trigger.TriggerType}'.", nameof(triggers));
            }
        }

        _triggersByType = byType;
        _pollableTriggers = triggerList.OfType<IPollableTrigger>().ToList();
        _triggerDefinitions = triggerDefinitions;
        _fireLedger = fireLedger;
        _runTrigger = runTrigger;
        _timeProvider = timeProvider;
        _logger = logger;
        _pollWindow = pollWindow ?? TimeSpan.FromSeconds(30);
    }

    /// <inheritdoc />
    public async Task RunPollingCycleAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();

        foreach (var trigger in _pollableTriggers)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<Domain.Entities.TriggerDefinition> definitions;
            try
            {
                definitions = await _triggerDefinitions.GetEnabledTriggersByTypeAsync(trigger.TriggerType, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load enabled trigger definitions for type {TriggerType}; skipping this poll cycle for that type.", trigger.TriggerType);
                continue;
            }

            foreach (var definition in definitions)
            {
                await EvaluateAndDispatchAsync(trigger, definition, BuildContext(definition, now), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async Task<TriggerResult> FireWebhookTriggerAsync(
        TriggerId triggerId,
        string? providedSecret,
        string? idempotencyKey,
        string? payload,
        CancellationToken cancellationToken = default)
    {
        var definition = await _triggerDefinitions.GetByIdAsync(triggerId, cancellationToken).ConfigureAwait(false);
        if (definition is null || !definition.IsEnabled || !_triggersByType.TryGetValue(definition.TriggerType, out var trigger))
        {
            // Deliberately the same fault message whether the trigger is missing, disabled, or
            // not a webhook type - not revealing which, so an unauthenticated caller cannot use
            // this endpoint to enumerate valid trigger ids.
            return TriggerResult.Fault("No active webhook trigger matches this request.");
        }

        var context = new TriggerContext
        {
            TriggerId = definition.TriggerId,
            WorkflowId = definition.WorkflowId,
            ConfigJson = definition.ConfigJson,
            EvaluationTimeUtc = _timeProvider.GetUtcNow(),
            PollWindow = _pollWindow,
            WebhookProvidedSecret = providedSecret,
            WebhookIdempotencyKey = idempotencyKey,
            WebhookPayload = payload
        };

        return await EvaluateAndDispatchAsync(trigger, definition, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Evaluates one trigger definition and, if it fires, records and starts the run - the single
    /// choke point both <see cref="RunPollingCycleAsync"/> and
    /// <see cref="FireWebhookTriggerAsync"/> funnel through, so idempotency is enforced in exactly
    /// one place regardless of which path a fire came from.
    /// </summary>
    /// <param name="trigger">The <see cref="ITrigger"/> implementation to evaluate with.</param>
    /// <param name="definition">The persisted trigger definition being evaluated.</param>
    /// <param name="context">The evaluation context built for this call.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <returns>The <see cref="TriggerResult"/> the trigger produced (or a synthesized fault, if
    /// the trigger itself misbehaved and threw).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Call trigger.EvaluateAsync, wrapped in a try/catch: per this component's LSP
    ///    requirement an ITrigger must never throw into the scheduler, but this defends against a
    ///    misbehaving implementation anyway rather than trusting every future implementation to
    ///    honor that contract perfectly.
    /// 2. If the result is faulted or not due, log (faulted only) and return without touching the
    ///    ledger or starting a run.
    /// 3. If due to fire, call ITriggerFireLedger.TryRecordFireAsync - this is the idempotency
    ///    checkpoint. Only a true return proceeds to start a run; a false return means this exact
    ///    occurrence already fired (e.g. before a scheduler restart) and is logged, not repeated,
    ///    and is reported as a duplicate because this call started nothing.
    /// 4. If starting the run fails (the Gateway refused or is down), release the occurrence so a
    ///    retry can start it, and report that no run started. A webhook caller can then retry; a
    ///    cron occurrence gets another attempt on later polls that still fall inside the poll window.
    /// </remarks>
    private async Task<TriggerResult> EvaluateAndDispatchAsync(
        ITrigger trigger,
        Domain.Entities.TriggerDefinition definition,
        TriggerContext context,
        CancellationToken cancellationToken)
    {
        TriggerResult result;
        try
        {
            result = await trigger.EvaluateAsync(context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Trigger {TriggerId} ({TriggerType}) threw during evaluation; treating as faulted.", definition.TriggerId, definition.TriggerType);
            return TriggerResult.Fault($"Trigger evaluation threw: {ex.Message}");
        }

        if (result.Faulted)
        {
            _logger.LogWarning("Trigger {TriggerId} ({TriggerType}) faulted: {FaultMessage}", definition.TriggerId, definition.TriggerType, result.FaultMessage);
            return result;
        }

        if (!result.ShouldFire)
        {
            return result;
        }

        var recorded = await _fireLedger.TryRecordFireAsync(definition.TriggerId, result.FireKey!, cancellationToken).ConfigureAwait(false);
        if (!recorded)
        {
            _logger.LogInformation(
                "Trigger {TriggerId} occurrence {FireKey} was already recorded as fired; suppressing duplicate run start.",
                definition.TriggerId, result.FireKey);
            return TriggerResult.Duplicate(result.FireKey!);
        }

        try
        {
            // EnvironmentName isn't part of a trigger definition today (a trigger starts "the"
            // run for its workflow); Prod is this component's documented default until a future
            // chunk's trigger authoring surface lets an author pick a target environment per
            // trigger. Flagged here rather than silently hardcoded without explanation.
            await _runTrigger.StartRunAsync(definition.WorkflowId, EnvironmentName.Prod, definition.TriggerId, result.FireKey!, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "IWorkflowRunTrigger.StartRunAsync failed for trigger {TriggerId}, occurrence {FireKey}; no run started.", definition.TriggerId, result.FireKey);
            await ReleaseOccurrenceAsync(definition, result.FireKey!).ConfigureAwait(false);
            return TriggerResult.StartFailed(result.FireKey!);
        }

        return result;
    }

    /// <summary>
    /// Releases an occurrence whose run did not start. Not tied to the request's cancellation token,
    /// because a cancelled start is one of the failures this cleans up after. A failure here is only
    /// logged: the caller already knows no run started, and the cost is a later retry being
    /// suppressed, which the error line makes diagnosable.
    /// </summary>
    /// <param name="definition">The trigger that fired.</param>
    /// <param name="fireKey">The occurrence to release.</param>
    private async Task ReleaseOccurrenceAsync(Domain.Entities.TriggerDefinition definition, string fireKey)
    {
        try
        {
            await _fireLedger.ReleaseFireAsync(definition.TriggerId, fireKey, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not release occurrence {FireKey} of trigger {TriggerId}; a retry of it will be suppressed as a duplicate.", fireKey, definition.TriggerId);
        }
    }

    /// <summary>Builds the polling-cycle evaluation context for one trigger definition at the given instant.</summary>
    private TriggerContext BuildContext(Domain.Entities.TriggerDefinition definition, DateTimeOffset now) => new()
    {
        TriggerId = definition.TriggerId,
        WorkflowId = definition.WorkflowId,
        ConfigJson = definition.ConfigJson,
        EvaluationTimeUtc = now,
        PollWindow = _pollWindow
    };
}
