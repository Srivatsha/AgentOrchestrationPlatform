// File: QueueTrigger.cs
// The ITrigger of type "Queue" (build-queue-consumer). OCP in action: the scheduler loop learns nothing new; it already keys triggers by type, and this one is registered beside
// Cron and Webhook. A Queue trigger is NOT pollable and never "fires" from an evaluation: it is driven by the queue worker (one run per claimed item), so EvaluateAsync only
// answers whether the configuration is sound, and never returns Fire. In particular the anonymous webhook route cannot start a run through a Queue trigger id: the answer there is
// the same fault (401) as any other trigger that is not a webhook.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

/// <summary>The Queue trigger kind: configuration validation only; the queue worker does the consuming.</summary>
public sealed class QueueTrigger : ITrigger
{
    /// <inheritdoc />
    public string TriggerType => QueueTriggerConfig.TriggerType;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Parse the configuration strictly (a queue id and a limit of at least 1).
    /// 2. A bad configuration is a fault that says so; a good one is still a fault for this entry point ("started by the queue worker"), because nothing may start a run from here.
    /// </remarks>
    public Task<TriggerResult> EvaluateAsync(TriggerContext context) =>
        Task.FromResult(QueueTriggerConfig.TryParse(context.ConfigJson, out _)
            ? TriggerResult.Fault("A Queue trigger is started by the queue worker, never by an evaluation.")
            : TriggerResult.Fault("Queue trigger configuration is not valid: it needs a queue id and a concurrency limit of at least 1."));
}
