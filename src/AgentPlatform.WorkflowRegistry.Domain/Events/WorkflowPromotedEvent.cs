// File: WorkflowPromotedEvent.cs
// Raised after IPromotionService.PromoteAsync commits, per its own doc comment's Step 4: "Emit a
// WorkflowPromoted event so Runners can pre-warm caches." Published through
// Application/Interfaces/IDomainEventPublisher.cs, implemented in Infrastructure - see that
// interface's file header for why the current implementation is a documented stub rather than a
// real event bus (no message bus/event bus decision has been made platform-wide yet).

namespace AgentPlatform.WorkflowRegistry.Domain.Events;

/// <summary>Raised once a promotion (or rollback, which is modeled as a promotion to a prior
/// version for this event's purposes) has committed.</summary>
public sealed class WorkflowPromotedEvent
{
    /// <summary>The workflow that was promoted.</summary>
    public ValueObjects.WorkflowId WorkflowId { get; }

    /// <summary>The environment the version is now live in.</summary>
    public ValueObjects.EnvironmentName Environment { get; }

    /// <summary>The version now promoted.</summary>
    public ValueObjects.WorkflowVersionId PromotedVersionId { get; }

    /// <summary>When the promotion committed, in UTC.</summary>
    public DateTime PromotedAtUtc { get; }

    /// <summary>
    /// Creates the event describing one completed promotion.
    /// </summary>
    /// <param name="workflowId">The workflow that was promoted.</param>
    /// <param name="environment">The environment the version is now live in.</param>
    /// <param name="promotedVersionId">The version now promoted.</param>
    /// <param name="promotedAtUtc">When the promotion committed, in UTC.</param>
    public WorkflowPromotedEvent(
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
