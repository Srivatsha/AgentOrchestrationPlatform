// File: WorkflowPromotion.cs
// Domain shape for registry.WorkflowPromotions - the current promoted-version pointer per
// (workflow, environment). Exactly one row per pair, overwritten (never inserted twice) on every
// promote/rollback - PromotionHistoryEntry is the append-only audit trail this row's history is
// reconstructed from.

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>The current promoted version pointer for one (workflow, environment) pair.</summary>
public sealed class WorkflowPromotion
{
    /// <summary>The workflow being promoted.</summary>
    public ValueObjects.WorkflowId WorkflowId { get; }

    /// <summary>The environment this pointer applies to.</summary>
    public ValueObjects.EnvironmentName Environment { get; }

    /// <summary>The version currently promoted (live) in <see cref="Environment"/>.</summary>
    public ValueObjects.WorkflowVersionId PromotedVersionId { get; }

    /// <summary>When this pointer was last updated, in UTC.</summary>
    public DateTime PromotedAtUtc { get; }

    /// <summary>
    /// Creates the current promotion pointer for one (workflow, environment) pair.
    /// </summary>
    /// <param name="workflowId">The workflow being promoted.</param>
    /// <param name="environment">The target environment.</param>
    /// <param name="promotedVersionId">The version now live in <paramref name="environment"/>.</param>
    /// <param name="promotedAtUtc">When this pointer was set, in UTC.</param>
    public WorkflowPromotion(
        ValueObjects.WorkflowId workflowId,
        ValueObjects.EnvironmentName environment,
        ValueObjects.WorkflowVersionId promotedVersionId,
        DateTime promotedAtUtc)
    {
        WorkflowId = workflowId;
        Environment = environment;
        PromotedVersionId = promotedVersionId;
        PromotedAtUtc = promotedAtUtc;
    }
}
