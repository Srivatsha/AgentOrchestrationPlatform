// File: ITriggerScheduler.cs
// Named in component-technical-specification.md §4's Responsibility/SRP section ("ITriggerScheduler
// (cron/webhook/file triggers)") but not given a full member list there - this chunk designs its
// members from the DIP note ("ITriggerScheduler depends on IWorkflowRunTrigger... rather than
// constructing an HTTP client itself") and the Definition of Done ("Trigger evaluation is
// idempotent... test this explicitly"). Two entry points, not one: RunPollingCycleAsync for
// time-based triggers the Worker's hosted service calls on a fixed interval, and
// FireWebhookTriggerAsync for the Api's webhook endpoint to call synchronously per inbound
// request - both funnel through the same idempotency (ITriggerFireLedger) and run-starting
// (IWorkflowRunTrigger) plumbing, so the fire-once guarantee is enforced in exactly one place.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>
/// Orchestrates every registered <see cref="ITrigger"/> polymorphically: polling time-based
/// triggers on a schedule, and evaluating event-driven (webhook) triggers on demand - both paths
/// idempotent against a scheduler/process restart.
/// </summary>
public interface ITriggerScheduler
{
    /// <summary>
    /// Evaluates every enabled, persisted trigger definition whose type matches a registered
    /// <see cref="IPollableTrigger"/>, starting a run for each one newly due to fire.
    /// </summary>
    /// <param name="cancellationToken">Propagates cancellation of the polling cycle.</param>
    /// <remarks>
    /// Steps:
    /// 1. For each registered IPollableTrigger implementation, load every enabled
    ///    TriggerDefinition of its TriggerType from ITriggerDefinitionRepository.
    /// 2. Evaluate each definition via the matching ITrigger.EvaluateAsync, wrapped so an
    ///    unexpected exception from a misbehaving implementation is converted into a faulted
    ///    result rather than aborting the whole cycle (LSP: the scheduler must survive a
    ///    misconfigured trigger).
    /// 3. For a result that should fire, attempt an idempotent record via
    ///    ITriggerFireLedger.TryRecordFireAsync; only on success does it call
    ///    IWorkflowRunTrigger.StartRunAsync - a scheduler restart re-evaluating the same due
    ///    occurrence finds the ledger entry already present and suppresses the duplicate run.
    /// </remarks>
    Task RunPollingCycleAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates one webhook trigger on demand, in response to an inbound authenticated request.
    /// </summary>
    /// <param name="triggerId">The trigger being invoked.</param>
    /// <param name="providedSecret">The caller-supplied shared secret, checked against the
    /// trigger's stored secret hash before anything else happens - per this component's Do-not
    /// list, a webhook payload is never evaluated before the caller is authenticated.</param>
    /// <param name="idempotencyKey">An optional caller-supplied idempotency key, used as the fire
    /// key so an at-least-once retry of the same webhook call never starts a second run.</param>
    /// <param name="payload">The raw request payload, opaque to this component.</param>
    /// <param name="cancellationToken">Propagates cancellation of the evaluation.</param>
    /// <returns>The <see cref="TriggerResult"/> the underlying <see cref="ITrigger"/> produced -
    /// callers map <see cref="TriggerResult.Faulted"/> to an HTTP error, never leaking why.</returns>
    Task<TriggerResult> FireWebhookTriggerAsync(
        TriggerId triggerId,
        string? providedSecret,
        string? idempotencyKey,
        string? payload,
        CancellationToken cancellationToken = default);
}
