// File: PromotionHistoryRecord.cs
// EF Core-mapped persistence shape for registry.PromotionHistory - the append-only audit trail.
// UPDATE/DELETE are denied to the application role at the database level
// (build-data-model-migrations' 0011_SecurityGrants_AppRole.sql); this record is only ever
// inserted, never updated, from application code - enforced by convention here since EF Core
// itself has no per-entity "insert-only" mode, matching the DB-level guarantee.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.PromotionHistory</c>.</summary>
public sealed class PromotionHistoryRecord
{
    /// <summary>Primary key.</summary>
    public Guid PromotionHistoryId { get; set; }

    /// <summary>The workflow this entry concerns.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>The environment this entry concerns.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The version promoted/rolled-back away from - <c>null</c> for a first-ever promotion.</summary>
    public Guid? FromVersionId { get; set; }

    /// <summary>The version that became current.</summary>
    public Guid ToVersionId { get; set; }

    /// <summary>The user who performed this action.</summary>
    public Guid PerformedBy { get; set; }

    /// <summary><c>"Promote"</c> or <c>"Rollback"</c>.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>When this action was performed, UTC.</summary>
    public DateTime PerformedAt { get; set; }
}
