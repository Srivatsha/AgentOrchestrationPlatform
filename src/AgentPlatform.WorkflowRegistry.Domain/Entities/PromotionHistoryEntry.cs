// File: PromotionHistoryEntry.cs
// Domain shape for one append-only registry.PromotionHistory row. Never updated or deleted once
// inserted - enforced at the database-role level by build-data-model-migrations'
// 0011_SecurityGrants_AppRole.sql (DENY UPDATE, DELETE ON registry.PromotionHistory), and never
// exposed by this component's API through any method that could mutate it.

using AgentPlatform.WorkflowRegistry.Domain.Enums;

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>One immutable audit entry recording a single promote or rollback action.</summary>
public sealed class PromotionHistoryEntry
{
    /// <summary>The entry's identity.</summary>
    public Guid PromotionHistoryId { get; }

    /// <summary>The workflow this entry concerns.</summary>
    public ValueObjects.WorkflowId WorkflowId { get; }

    /// <summary>The environment this entry concerns.</summary>
    public ValueObjects.EnvironmentName Environment { get; }

    /// <summary>The version that was promoted/rolled-back away from - <c>null</c> the first time
    /// a workflow is ever promoted to a given environment.</summary>
    public ValueObjects.WorkflowVersionId? FromVersionId { get; }

    /// <summary>The version that became the new promoted pointer.</summary>
    public ValueObjects.WorkflowVersionId ToVersionId { get; }

    /// <summary>The user who performed this action.</summary>
    public ValueObjects.UserId PerformedBy { get; }

    /// <summary>Whether this entry records a promotion or a rollback.</summary>
    public PromotionAction Action { get; }

    /// <summary>When this action was performed, in UTC.</summary>
    public DateTime PerformedAtUtc { get; }

    /// <summary>
    /// Creates a new, immutable promotion/rollback audit entry.
    /// </summary>
    /// <param name="promotionHistoryId">The entry's identity.</param>
    /// <param name="workflowId">The workflow this entry concerns.</param>
    /// <param name="environment">The environment this entry concerns.</param>
    /// <param name="fromVersionId">The prior version, or <c>null</c> for a first-ever promotion.</param>
    /// <param name="toVersionId">The version that became current.</param>
    /// <param name="performedBy">The user who performed this action.</param>
    /// <param name="action">Promote or Rollback.</param>
    /// <param name="performedAtUtc">When this action was performed, in UTC.</param>
    public PromotionHistoryEntry(
        Guid promotionHistoryId,
        ValueObjects.WorkflowId workflowId,
        ValueObjects.EnvironmentName environment,
        ValueObjects.WorkflowVersionId? fromVersionId,
        ValueObjects.WorkflowVersionId toVersionId,
        ValueObjects.UserId performedBy,
        PromotionAction action,
        DateTime performedAtUtc)
    {
        PromotionHistoryId = promotionHistoryId;
        WorkflowId = workflowId;
        Environment = environment;
        FromVersionId = fromVersionId;
        ToVersionId = toVersionId;
        PerformedBy = performedBy;
        Action = action;
        PerformedAtUtc = performedAtUtc;
    }
}
