// File: ITriggerAudit.cs
// The audit port of the trigger admin surface (build-queue-consumer, threat note QC20). The Registry does not know the shared audit component: it states WHAT happened here
// (trigger created, updated, enabled, disabled, deleted, granted or refused) and the Platform API host writes it through IAuditWriter (PlatformApi/QueueConsumerAudit.cs).
// Ids only: never a webhook secret or its hash, never a cron expression's owner, never free text from the caller.

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>What was done to a trigger.</summary>
public enum TriggerChange
{
    /// <summary>A trigger was created.</summary>
    Created,

    /// <summary>A trigger's settings (the Queue trigger's concurrency limit) were changed.</summary>
    Updated,

    /// <summary>A trigger was enabled.</summary>
    Enabled,

    /// <summary>A trigger was disabled.</summary>
    Disabled,

    /// <summary>A trigger was deleted.</summary>
    Deleted,
}

/// <summary>The audit event type names of trigger administration (category triggers). The Registry routes declare them with [Audited]; the Platform API host registers their definitions and writes them (TriggerAuditAdapter), so the request pipeline writes no second row for the same event.</summary>
public static class TriggerAuditEventTypes
{
    /// <summary>A trigger was created.</summary>
    public const string Created = "triggers.trigger.created";

    /// <summary>A trigger was updated.</summary>
    public const string Updated = "triggers.trigger.updated";

    /// <summary>A trigger was enabled.</summary>
    public const string Enabled = "triggers.trigger.enabled";

    /// <summary>A trigger was disabled.</summary>
    public const string Disabled = "triggers.trigger.disabled";

    /// <summary>A trigger was deleted.</summary>
    public const string Deleted = "triggers.trigger.deleted";
}

/// <summary>One audited trigger action.</summary>
/// <param name="Change">What was done.</param>
/// <param name="Granted">True when the change was applied; false when it was refused.</param>
/// <param name="ReasonCode">A fixed code for a refusal (for example QUEUE_NOT_FOUND, LIMIT_ABOVE_CEILING, TRIGGER_NOT_FOUND, WORKFLOW_NOT_FOUND, INVALID); null when granted.</param>
/// <param name="TenantId">The caller's tenant (from the validated claim).</param>
/// <param name="WorkflowId">The workflow the route addressed.</param>
/// <param name="ProjectId">The workflow's project, if known.</param>
/// <param name="TriggerId">The trigger, if there is one (none for a refused create).</param>
/// <param name="TriggerType">Cron, Webhook or Queue, if known.</param>
/// <param name="QueueId">The queue of a Queue trigger, if any.</param>
/// <param name="MaxConcurrency">The limit of a Queue trigger, if any.</param>
public sealed record TriggerAuditRecord(
    TriggerChange Change,
    bool Granted,
    string? ReasonCode,
    Guid TenantId,
    Guid WorkflowId,
    Guid? ProjectId,
    Guid? TriggerId,
    string? TriggerType,
    Guid? QueueId,
    int? MaxConcurrency);

/// <summary>Records trigger administration in the platform audit trail.</summary>
public interface ITriggerAudit
{
    /// <summary>Records one trigger action under the ambient caller context of the request.</summary>
    /// <param name="record">What happened.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the record is written. A granted write that fails throws (the route then answers 500 although the change was applied, so the gap is loud, never silent); a refusal's failure is logged by the implementation and swallowed.</returns>
    Task RecordAsync(TriggerAuditRecord record, CancellationToken cancellationToken = default);
}
