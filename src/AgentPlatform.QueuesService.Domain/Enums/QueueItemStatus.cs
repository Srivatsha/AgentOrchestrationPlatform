// File: QueueItemStatus.cs
// In-process mirror of ref.QueueItemStatusCodes (data-model-specification.md §4.1: "New",
// "InProgress", "Successful", "Failed", "Abandoned" - StatusId 1-5 respectively, seeded by
// 0016_Queues_SchemaAndTables.sql). A categorical value backed by a real ref.* table, never a bare
// string/enum invented ad hoc - the numeric codes here exist purely to round-trip the TINYINT
// column efficiently; ref.QueueItemStatusCodes remains the single source of truth for the
// code/description pairing, matching build-projects-service's ProjectStatus.cs precedent exactly.

namespace AgentPlatform.QueuesService.Domain.Enums;

/// <summary>A queue item's lifecycle state, per component-technical-specification.md §16's
/// <c>IQueueConsumer</c> remarks: New -&gt; InProgress -&gt; (Successful | Failed | Abandoned), where
/// Abandoned is the stale-claim sweep's persisted outcome; Failed and Abandoned items return to New
/// only through a manual re-queue.</summary>
public enum QueueItemStatus : byte
{
    /// <summary>Awaiting a consumer; eligible for <c>ClaimNextAsync</c>. Every new item starts here
    /// and only here - <c>IQueueWriter.AddItemAsync</c> never produces any other status.</summary>
    New = 1,

    /// <summary>Claimed by a consumer; <c>StartedAt</c>/<c>ProcessedByConsumerId</c> are set.</summary>
    InProgress = 2,

    /// <summary><c>CompleteAsync</c> reported a successful outcome. Terminal.</summary>
    Successful = 3,

    /// <summary><c>FailAsync</c> was called and <c>MaxRetries</c> is exhausted. Terminal.</summary>
    Failed = 4,

    /// <summary>Written by the stale-claim sweep (<c>IQueueMaintenanceService</c>) for an item whose
    /// claim went stale (a crashed worker), distinguishing it from a genuine <see cref="Failed"/>.
    /// A persisted status that is not retried automatically: it waits for a manual re-queue
    /// (<c>IWorkQueueManagementService.RequeueItemAsync</c>). The dead worker's claim is kept, so a
    /// late Complete/Fail is refused.</summary>
    Abandoned = 5,
}

/// <summary>Conversions between <see cref="QueueItemStatus"/> and <c>ref.QueueItemStatusCodes.StatusId</c>.</summary>
public static class QueueItemStatusExtensions
{
    /// <summary>Returns the <c>ref.QueueItemStatusCodes.StatusId</c> this status round-trips to.</summary>
    /// <param name="status">The status to convert.</param>
    public static byte ToStatusId(this QueueItemStatus status) => (byte)status;

    /// <summary>
    /// Parses a <c>ref.QueueItemStatusCodes.StatusId</c> value read back from the database into its
    /// <see cref="QueueItemStatus"/>.
    /// </summary>
    /// <param name="statusId">The raw TINYINT value read from <c>queues.QueueItems.StatusId</c>.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown for any value not seeded in
    /// <c>ref.QueueItemStatusCodes</c> - this would mean the application and schema have drifted
    /// out of sync, which must fail loudly rather than silently default.</exception>
    public static QueueItemStatus ParseStatusId(byte statusId) => statusId switch
    {
        1 => QueueItemStatus.New,
        2 => QueueItemStatus.InProgress,
        3 => QueueItemStatus.Successful,
        4 => QueueItemStatus.Failed,
        5 => QueueItemStatus.Abandoned,
        _ => throw new ArgumentOutOfRangeException(nameof(statusId), statusId, "Unrecognized ref.QueueItemStatusCodes.StatusId."),
    };
}
