// File: TriggerContext.cs
// The input ITrigger.EvaluateAsync receives, per component-technical-specification.md §4's Core
// contracts. Carries enough for both the scheduler's periodic cron poll and an on-demand webhook
// invocation - a single shape rather than two, so ITriggerScheduler can treat every registered
// ITrigger polymorphically (OCP: a future FileArrival/QueueMessage trigger reuses this same type).

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>
/// Everything an <see cref="Interfaces.ITrigger"/> implementation needs to decide whether it is
/// due to fire right now.
/// </summary>
public sealed class TriggerContext
{
    /// <summary>The trigger definition being evaluated.</summary>
    public required Domain.ValueObjects.TriggerId TriggerId { get; init; }

    /// <summary>The workflow this trigger would start a run of.</summary>
    public required Domain.ValueObjects.WorkflowId WorkflowId { get; init; }

    /// <summary>The trigger's persisted, type-specific JSON configuration
    /// (<c>registry.Triggers.ConfigJson</c>).</summary>
    public required string ConfigJson { get; init; }

    /// <summary>The instant this evaluation is happening, in UTC - used by <c>CronTrigger</c> to
    /// decide whether a scheduled occurrence falls due.</summary>
    public required DateTimeOffset EvaluationTimeUtc { get; init; }

    /// <summary>
    /// For a time-based trigger, how far back from <see cref="EvaluationTimeUtc"/> to look for a
    /// due occurrence - normally the scheduler's own poll interval, so an occurrence is never
    /// missed between two consecutive polls and never double-counted across them.
    /// </summary>
    public TimeSpan PollWindow { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>For a webhook trigger, the secret the caller supplied (e.g. from a header),
    /// checked against the trigger's stored secret hash. <c>null</c> for a non-webhook evaluation.</summary>
    public string? WebhookProvidedSecret { get; init; }

    /// <summary>For a webhook trigger, an optional caller-supplied idempotency key used as the
    /// fire key - without one, at-least-once delivery cannot be deduplicated beyond a single
    /// exact retry of the same key. <c>null</c> for a non-webhook evaluation.</summary>
    public string? WebhookIdempotencyKey { get; init; }

    /// <summary>For a webhook trigger, the raw request payload, opaque to this component.</summary>
    public string? WebhookPayload { get; init; }
}
