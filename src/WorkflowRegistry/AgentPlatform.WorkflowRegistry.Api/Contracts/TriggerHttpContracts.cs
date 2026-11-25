// File: TriggerHttpContracts.cs
// Wire shapes for TriggerAdminEndpoints. Property names serialize camelCase (the minimal-API
// default), which is what Studio's trigger client reads.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Body of <c>POST /api/v1/workflows/{id}/triggers</c>.</summary>
public sealed class CreateTriggerHttpRequest
{
    /// <summary><c>"Cron"</c>, <c>"Webhook"</c> or <c>"Queue"</c>.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The 5-field UTC cron expression; required for <c>"Cron"</c>, ignored otherwise.</summary>
    public string? CronExpression { get; set; }

    /// <summary>The queue to consume; required for <c>"Queue"</c> (it must be a queue of the workflow's own project), ignored otherwise.</summary>
    public Guid? QueueId { get; set; }

    /// <summary>For <c>"Queue"</c>: the most runs of this trigger active at once. Optional, default 1; at least 1 and at most the tenant's ceiling (400 above it).</summary>
    public int? MaxConcurrency { get; set; }
}

/// <summary>Body of <c>PUT .../triggers/{triggerId}</c> (changes a Queue trigger's concurrency limit).</summary>
public sealed class UpdateQueueTriggerHttpRequest
{
    /// <summary>The new limit: at least 1 and at most the tenant's ceiling.</summary>
    public int MaxConcurrency { get; set; }
}

/// <summary>Body of <c>PUT .../triggers/{triggerId}/enabled</c>.</summary>
public sealed class SetTriggerEnabledHttpRequest
{
    /// <summary>The desired state.</summary>
    public bool Enabled { get; set; }
}

/// <summary>One trigger. Carries no secret or secret hash.</summary>
public sealed class TriggerHttpResponse
{
    /// <summary>Trigger id (the webhook URL's route segment).</summary>
    public Guid TriggerId { get; set; }

    /// <summary>Owning workflow.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary><c>"Cron"</c>, <c>"Webhook"</c> or <c>"Queue"</c>.</summary>
    public string TriggerType { get; set; } = string.Empty;

    /// <summary>Whether the trigger is active.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>Cron expression (Cron triggers only).</summary>
    public string? CronExpression { get; set; }

    /// <summary>Next scheduled fire, UTC (enabled Cron triggers only).</summary>
    public DateTime? NextFireUtc { get; set; }

    /// <summary>Last recorded fire, UTC.</summary>
    public DateTime? LastFiredUtc { get; set; }

    /// <summary>The queue the trigger consumes (Queue triggers only).</summary>
    public Guid? QueueId { get; set; }

    /// <summary>The most runs the trigger keeps active at once (Queue triggers only).</summary>
    public int? MaxConcurrency { get; set; }
}

/// <summary>Response to creating a trigger.</summary>
public sealed class CreatedTriggerHttpResponse
{
    /// <summary>The stored trigger.</summary>
    public TriggerHttpResponse Trigger { get; set; } = new();

    /// <summary>The webhook shared secret, present ONLY here and only for a webhook trigger. Cannot be retrieved again.</summary>
    public string? WebhookSecret { get; set; }
}
