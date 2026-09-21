// File: ITrigger.cs
// The literal contract from component-technical-specification.md §4's Core contracts block. OCP:
// new trigger kinds (FileArrival, QueueMessage) implement this and register in DI; the scheduler
// loop (Application/Services/TriggerSchedulerService.cs) never grows a new case per trigger type.

using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>One pluggable trigger kind (cron, webhook, file-arrival, queue-message).</summary>
public interface ITrigger
{
    /// <summary>The discriminator matching <c>registry.Triggers.TriggerType</c> (e.g. <c>"Cron"</c>).</summary>
    string TriggerType { get; }

    /// <summary>Polled or invoked by the scheduler; never throws - faults are reported in the result.</summary>
    /// <param name="context">Everything needed to decide whether this trigger is due to fire.</param>
    /// <returns>A <see cref="TriggerResult"/> describing whether to fire, and if so, its
    /// deterministic fire key.</returns>
    Task<TriggerResult> EvaluateAsync(TriggerContext context);
}

/// <summary>
/// Marks an <see cref="ITrigger"/> implementation as time/interval-based, so
/// <see cref="ITriggerScheduler.RunPollingCycleAsync"/> knows to poll it. Event-driven trigger
/// kinds (webhook) do not implement this - they are evaluated only when
/// <see cref="ITriggerScheduler.FireWebhookTriggerAsync"/> is called directly by an inbound
/// request. A future FileArrival/QueueMessage trigger implementing this marker is picked up by
/// the scheduler loop automatically, with no change to the loop itself - the OCP guarantee this
/// component's checklist requires.
/// </summary>
public interface IPollableTrigger : ITrigger
{
}
