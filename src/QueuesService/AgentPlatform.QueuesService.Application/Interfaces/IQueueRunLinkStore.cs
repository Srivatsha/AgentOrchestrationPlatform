// File: IQueueRunLinkStore.cs
// The item-to-run link of the queue consumer (build-queue-consumer): queues.QueueItemRuns, one row per (item, attempt), written BEFORE the run is started with a pre-assigned
// run id. This port is the system-level side of the consumer (no ambient tenant, like IQueueMaintenanceService): the worker reserves a link, and the set-based reconcile
// reads finished runs of InProgress items in one query. Every query joins the claim (the item is InProgress, claimed by the link's trigger, with the link's ClaimedAt), so a
// link of an older claim or an already reconciled item never shows up again.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>Writes and reads the links between claimed queue items and the runs started for them.</summary>
public interface IQueueRunLinkStore
{
    /// <summary>Reserves the next attempt of an item for a pre-assigned run id, but only while the item is still claimed by that trigger with that claim time.</summary>
    /// <param name="itemId">The claimed item.</param>
    /// <param name="triggerId">The Queue trigger (the consumer id on the claim).</param>
    /// <param name="claimedAtUtc">The item's StartedAt as returned by the claim; ties the link to this one claim.</param>
    /// <param name="runId">The run id that the start-run seam will use.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>The attempt number (1 for the first run ever started for the item, rising across retries and manual re-queues), or 0 when the claim is no longer held.</returns>
    Task<int> ReserveAttemptAsync(Guid itemId, Guid triggerId, DateTime claimedAtUtc, Guid runId, CancellationToken cancellationToken);

    /// <summary>Deletes a reserved link whose run was never started (the start was refused or failed before a run row existed).</summary>
    /// <param name="runId">The reserved run id.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task DiscardUnstartedAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Lists InProgress items whose current claim's run has reached a terminal status, with what the Runner recorded (one set-based query).</summary>
    /// <param name="max">The most rows to return.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Finished item runs, oldest completion first.</returns>
    Task<IReadOnlyList<FinishedItemRun>> ListFinishedAsync(int max, CancellationToken cancellationToken);

    /// <summary>Lists runs of InProgress items that are still non-terminal and have been for a while, and were not checked against the engine recently.</summary>
    /// <param name="startedBeforeUtc">Only links started before this instant.</param>
    /// <param name="notCheckedSinceUtc">Only links never checked, or last checked before this instant.</param>
    /// <param name="max">The most rows to return.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Active runs worth asking the engine about.</returns>
    Task<IReadOnlyList<ActiveItemRun>> ListActiveRunsToCheckAsync(DateTime startedBeforeUtc, DateTime notCheckedSinceUtc, int max, CancellationToken cancellationToken);

    /// <summary>Records that the engine was asked about a run, so it is not asked again until the re-check interval has passed.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="checkedAtUtc">When the check happened.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    Task MarkCheckedAsync(Guid runId, DateTime checkedAtUtc, CancellationToken cancellationToken);

    /// <summary>Tells whether the linked run row still exists in status Queued (it was inserted, nothing cancelled or dispatched it).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>True when the run is still Queued; false when it is any other status or has no row.</returns>
    Task<bool> IsRunStillQueuedAsync(Guid runId, CancellationToken cancellationToken);

    /// <summary>Fails a run that never reached the engine (status Queued or Dispatched, no orchestration instance) so the item can be retried.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="errorCategory">Recorded in execution.RunOutputs.ErrorCategory (for example Transient).</param>
    /// <param name="errorDetail">Recorded in execution.RunOutputs.ErrorDetail; fixed text, never run data.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>True when the run row changed.</returns>
    Task<bool> FailUndispatchedRunAsync(Guid runId, string errorCategory, string errorDetail, CancellationToken cancellationToken);
}
