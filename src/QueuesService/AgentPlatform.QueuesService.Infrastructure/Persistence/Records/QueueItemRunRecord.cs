// File: QueueItemRunRecord.cs
// The EF Core-mapped shape the Queues context needs for the queue consumer (build-queue-consumer): the item-to-run link (queues.QueueItemRuns). It does not implement
// IHasTenant (the link has no tenant column; reaching a tenant goes through the item's queue like every other item table). The context reads it for the item list
// (last run id, attempts); the worker's writes and the set-based reconcile use SqlQueueRunLinkStore (raw SQL).

namespace AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>queues.QueueItemRuns</c>.</summary>
public sealed class QueueItemRunRecord
{
    /// <summary>The claimed item.</summary>
    public Guid ItemId { get; set; }

    /// <summary>The attempt number (with <see cref="ItemId"/>, the primary key).</summary>
    public int Attempt { get; set; }

    /// <summary>The run id reserved for this attempt.</summary>
    public Guid RunId { get; set; }

    /// <summary>The Queue trigger that claimed the item.</summary>
    public Guid TriggerId { get; set; }

    /// <summary>The item's StartedAt at claim time; ties the link to one claim.</summary>
    public DateTime ClaimedAt { get; set; }

    /// <summary>When the link was written.</summary>
    public DateTime StartedAt { get; set; }

    /// <summary>When the engine was last asked about the run, if ever.</summary>
    public DateTime? LastReconciledAt { get; set; }
}
