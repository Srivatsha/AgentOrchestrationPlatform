// File: TriggerAdminModels.cs
// Read/write shapes for the trigger management surface Studio uses (list / create / enable-disable).
// Kept apart from TriggerDefinition (the scheduler's read model) because the admin view needs
// derived, display-only facts - the next scheduled fire, the last recorded fire - that the
// scheduler itself never needs.

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>One trigger as Studio displays it. Never carries a webhook secret or its hash.</summary>
/// <param name="TriggerId">The trigger's id (also the webhook URL's route segment).</param>
/// <param name="WorkflowId">The workflow the trigger starts runs of.</param>
/// <param name="TriggerType"><c>"Cron"</c> or <c>"Webhook"</c> for triggers created through this surface.</param>
/// <param name="IsEnabled">Whether the scheduler / webhook endpoint currently honours the trigger.</param>
/// <param name="CronExpression">The 5-field UTC cron expression for a Cron trigger; null otherwise.</param>
/// <param name="NextFireUtc">The next scheduled occurrence for an enabled Cron trigger; null otherwise.</param>
/// <param name="LastFiredUtc">When the trigger last recorded a fire (cron occurrence or webhook call), if ever.</param>
/// <param name="QueueId">The queue a Queue trigger consumes; null for other types.</param>
/// <param name="MaxConcurrency">The most runs a Queue trigger keeps active at once; null for other types.</param>
public sealed record TriggerSummary(
    Guid TriggerId,
    Guid WorkflowId,
    string TriggerType,
    bool IsEnabled,
    string? CronExpression,
    DateTime? NextFireUtc,
    DateTime? LastFiredUtc,
    Guid? QueueId = null,
    int? MaxConcurrency = null);

/// <summary>The result of creating a trigger.</summary>
/// <param name="Trigger">The stored trigger.</param>
/// <param name="WebhookSecret">For a webhook trigger, the plaintext shared secret - returned exactly once,
/// because only its SHA-256 hash is persisted and it can never be shown again. Null for other types.</param>
public sealed record CreatedTrigger(TriggerSummary Trigger, string? WebhookSecret);
