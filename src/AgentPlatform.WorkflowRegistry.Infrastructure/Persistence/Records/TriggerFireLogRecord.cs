// File: TriggerFireLogRecord.cs
// EF Core-mapped persistence shape for registry.TriggerFireLog - see
// 0012_Registry_WorkflowRegistryExtensions.sql's header for the full rationale behind this
// component-added table.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.TriggerFireLog</c>.</summary>
public sealed class TriggerFireLogRecord
{
    /// <summary>Part of the composite primary key: the trigger that fired.</summary>
    public Guid TriggerId { get; set; }

    /// <summary>Part of the composite primary key: the deterministic occurrence key.</summary>
    public string FireKey { get; set; } = string.Empty;

    /// <summary>When this fire was recorded, UTC.</summary>
    public DateTime FiredAt { get; set; }
}
