// File: QueueItemClaimMismatchException.cs
// Thrown by IQueueConsumer.CompleteAsync/FailAsync when the given ItemId exists but the calling
// consumer does not hold its current claim (ProcessedByConsumerId does not match, or the item is
// not InProgress) - component-technical-specification.md §16's Security checklist, verbatim: "A
// consumer can only complete/fail the specific item it holds the current claim on - enforced by
// the conditional update's ProcessedByConsumerId predicate, not by trusting the caller's
// self-reported item id alone." This is the Do-not list's own wording, enforced here as a real,
// named failure mode rather than a silent no-op.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a consumer attempts to complete or fail a queue item it does not currently
/// hold the claim on.</summary>
public sealed class QueueItemClaimMismatchException : Exception
{
    /// <summary>The item id the caller attempted to act on.</summary>
    public Guid ItemId { get; }

    /// <summary>The consumer id the caller claimed to be.</summary>
    public Guid ConsumerId { get; }

    /// <summary>Creates the exception for the given mismatched claim attempt.</summary>
    /// <param name="itemId">The item id the caller attempted to act on.</param>
    /// <param name="consumerId">The consumer id the caller claimed to be.</param>
    public QueueItemClaimMismatchException(Guid itemId, Guid consumerId)
        : base($"Consumer '{consumerId}' does not hold the current claim on queue item '{itemId}' (it is not InProgress and/or claimed by a different consumer).")
    {
        ItemId = itemId;
        ConsumerId = consumerId;
    }
}
