// File: IQueueStaleClaimRecovery.cs
// The stale-claim sweep that REPORTS what it recovered (build-queue-consumer). IQueueMaintenanceService.RequeueAbandonedItemsAsync (section 16) is a fixed, void contract
// and stays; it now delegates to this, so the two can never disagree. The queue worker calls this one because it must audit each recovered item.
//
// Rule that is new with the consumer (threat note QC16): an item whose CURRENT claim already has a run (a link whose run row exists, active or finished) is NEVER recovered
// here, however old the claim is. A run paused on an approval for hours is alive; a finished run is resolved by the outcome reconcile, not by the sweep.

namespace AgentPlatform.QueuesService.Application.Interfaces;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>Recovers stale claims that have no live run, and says which items it touched.</summary>
public interface IQueueStaleClaimRecovery
{
    /// <summary>Recovers every InProgress item whose claim is older than the threshold and has no run.</summary>
    /// <param name="staleThreshold">How old a claim must be to count as stale.</param>
    /// <returns>The items recovered, each with its new status (New when retries remain, Abandoned when they are used up).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Compute the cutoff from the injected clock.
    /// 2. In ONE statement, across every tenant, take each InProgress item with StartedAt before the cutoff whose current claim has no linked run row; add one retry; set New (retries left)
    ///    or Abandoned (none left) exactly as IQueueMaintenanceService documents; OUTPUT the item, queue, tenant, project and new status.
    /// </remarks>
    Task<IReadOnlyList<RecoveredQueueItem>> RecoverAsync(TimeSpan staleThreshold);
}
