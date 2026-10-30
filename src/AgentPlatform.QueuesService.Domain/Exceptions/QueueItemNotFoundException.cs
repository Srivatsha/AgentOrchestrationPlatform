// File: QueueItemNotFoundException.cs
// Thrown by IQueueConsumer.CompleteAsync/FailAsync's diagnostic follow-up read when the given
// ItemId does not exist at all - distinguished from QueueItemClaimMismatchException (the item
// exists but this caller does not hold its current claim), the identical two-way split
// EfApprovalTaskStore.TryResolveAsync already proved between ApprovalTaskNotFoundException-shaped
// "not visible" and TaskAlreadyResolvedException-shaped "visible but not in the expected state."

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a given <c>ItemId</c> does not resolve to any real <c>queues.QueueItems</c> row.</summary>
public sealed class QueueItemNotFoundException : Exception
{
    /// <summary>The item id that failed to resolve.</summary>
    public Guid ItemId { get; }

    /// <summary>Creates the exception for the given missing item id.</summary>
    /// <param name="itemId">The item id that failed to resolve.</param>
    public QueueItemNotFoundException(Guid itemId)
        : base($"Queue item '{itemId}' does not exist.")
    {
        ItemId = itemId;
    }
}
