// File: QueueItemNotRequeueableException.cs
// Thrown by IWorkQueueManagementService.RequeueItemAsync when the item exists in the caller's own
// tenant but is not in a state a manual re-queue may act on. Per the 2026-11-07 owner decision (and
// component-technical-specification.md section 16), only Failed or Abandoned items may be re-queued;
// the Gateway maps this to 409. Distinct from QueueItemNotFoundException (404), which covers an
// unknown item and a foreign-tenant item alike.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

using AgentPlatform.QueuesService.Domain.Enums;

/// <summary>Thrown when a manual re-queue targets an item that is not Failed or Abandoned.</summary>
public sealed class QueueItemNotRequeueableException : Exception
{
    /// <summary>The item the caller tried to re-queue.</summary>
    public Guid ItemId { get; }

    /// <summary>The state the item was actually in when the re-queue was refused.</summary>
    public QueueItemStatus CurrentStatus { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="itemId">The item the caller tried to re-queue.</param>
    /// <param name="currentStatus">The item's actual state.</param>
    public QueueItemNotRequeueableException(Guid itemId, QueueItemStatus currentStatus)
        : base($"Queue item '{itemId}' is {currentStatus}; only Failed or Abandoned items can be re-queued.")
    {
        ItemId = itemId;
        CurrentStatus = currentStatus;
    }
}
