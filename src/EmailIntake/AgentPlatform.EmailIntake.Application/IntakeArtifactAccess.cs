// File: IntakeArtifactAccess.cs
// Who may read an email attachment (owner question Q1, architect decision pending owner; control EI-C27). An intake artifact is owned by its intake message, not by a
// run. A run may read it only when (a) the run was started for that message (execution.RunHistory.IntakeMessageId, written with the run row before the orchestration
// is scheduled; the workflow target) or (b) a grant row (intake.MessageArtifactGrants) links the message to the run (the queue target: written when a run claims the
// queue item whose Reference is email:<MessageId>). Same tenant AND same project are always required, and the callers still check the run's project against the
// artifact's. The queue consumer (build-queue-consumer) writes the grant before it dispatches the run of an item that came from an email; it finds the message server-side
// through IQueueItemMessageLookup (intake.Messages.QueueItemId), never from the item's Reference.

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Decides whether a run may read an intake message's artifacts.</summary>
public interface IIntakeArtifactReadPolicy
{
    /// <summary>True when the run was started for the message or holds a grant for it, in the same tenant and project.</summary>
    /// <param name="tenantId">The run's tenant (validated run context).</param>
    /// <param name="runId">The run.</param>
    /// <param name="messageId">The artifact's intake message.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when readable.</returns>
    Task<bool> MayReadAsync(Guid tenantId, Guid runId, Guid messageId, CancellationToken cancellationToken);
}

/// <summary>Writes the grant that lets a run claiming a message's queue item read its attachments.</summary>
public interface IMessageArtifactGrantStore
{
    /// <summary>Grants the run access to the message's artifacts when the run and the message share tenant and project.</summary>
    /// <param name="tenantId">The tenant (validated context of the claimer).</param>
    /// <param name="messageId">The message (from the claimed item's Reference email:&lt;MessageId&gt;).</param>
    /// <param name="runId">The run that claimed the item.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the grant exists afterwards; false when tenant or project do not match (nothing written).</returns>
    Task<bool> GrantAsync(Guid tenantId, Guid messageId, Guid runId, CancellationToken cancellationToken);
}

/// <summary>Finds the intake message a queue item was created for, server-side.</summary>
public interface IQueueItemMessageLookup
{
    /// <summary>Returns the message whose intake.Messages.QueueItemId is the item, in the given tenant AND project; null when there is none.</summary>
    /// <param name="tenantId">The queue's tenant (derived by the caller from the trigger's workflow).</param>
    /// <param name="projectId">The queue's project; a null or empty project never matches.</param>
    /// <param name="queueItemId">The claimed queue item.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The message id, or null for an item that no intake message created (the item's Reference is never consulted).</returns>
    /// <exception cref="InvalidOperationException">More than one message claims the item (should be impossible): the caller refuses rather than guess.</exception>
    Task<Guid?> FindMessageIdAsync(Guid tenantId, Guid? projectId, Guid queueItemId, CancellationToken cancellationToken);
}
