// File: WorkflowPromotionRecord.cs
// EF Core-mapped persistence shape for registry.WorkflowPromotions - the current promoted
// pointer per (WorkflowId, Environment). See WorkflowVersionRecord.cs's header for why this
// carries no TenantId of its own.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.WorkflowPromotions</c>.</summary>
public sealed class WorkflowPromotionRecord
{
    /// <summary>Part of the composite primary key: the workflow.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>Part of the composite primary key: the environment code.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The version currently promoted (live) in this environment.</summary>
    public Guid PromotedVersionId { get; set; }

    /// <summary>When this pointer was last set, UTC.</summary>
    public DateTime PromotedAt { get; set; }
}
