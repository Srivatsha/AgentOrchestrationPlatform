// File: TriggerRecord.cs
// EF Core-mapped persistence shape for registry.Triggers.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.Triggers</c>.</summary>
public sealed class TriggerRecord
{
    /// <summary>Primary key.</summary>
    public Guid TriggerId { get; set; }

    /// <summary>The workflow this trigger starts runs of.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>The trigger type discriminator (<c>"Cron"</c>, <c>"Webhook"</c>, etc.).</summary>
    public string TriggerType { get; set; } = string.Empty;

    /// <summary>Type-specific JSON configuration.</summary>
    public string ConfigJson { get; set; } = string.Empty;

    /// <summary>Whether this trigger is currently active.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>When the trigger was deleted (soft delete, build-queue-consumer); null while it exists. Run history keeps its foreign key to the row.</summary>
    public DateTime? DeletedAt { get; set; }
}
