// File: QueueNotFoundException.cs
// Thrown by IQueueWriter.AddItemAsync when the given QueueId does not resolve to a real
// queues.WorkQueues row visible to the ambient tenant - "wrong tenant" and "genuinely doesn't
// exist" collapse to this same exception, the identical "indistinguishable to the caller"
// discipline build-approvals-hitl's ApprovalTaskNotFoundException and build-projects-service's
// ProjectNotFoundException both already established for a tenant-scoped lookup miss.

namespace AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>Thrown when a given <c>QueueId</c> does not resolve to a real, ambient-tenant-visible
/// <c>queues.WorkQueues</c> row.</summary>
public sealed class QueueNotFoundException : Exception
{
    /// <summary>The queue id that failed to resolve.</summary>
    public Guid QueueId { get; }

    /// <summary>Creates the exception for the given missing/cross-tenant queue id.</summary>
    /// <param name="queueId">The queue id that failed to resolve.</param>
    public QueueNotFoundException(Guid queueId)
        : base($"Queue '{queueId}' does not exist or is not visible to the ambient tenant.")
    {
        QueueId = queueId;
    }
}
