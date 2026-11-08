// File: IQueueMaintenanceService.cs
// Signature from component-technical-specification.md §16. A system-level background sweep -
// no ambient tenant, no per-caller queues.manage check (mirroring build-approvals-hitl's
// SlaMonitorSweepService, which is likewise unauthenticated/unauthorized by design: it is invoked
// by this platform's own Worker host on a timer, never by an external caller).
// Changed 2026-11-08 (build-queue-operations, owner decision "option B"): a stale claim is retried
// while retries remain and marked Abandoned, not Failed, once they run out; see the remarks below.

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Background sweep recovering items stuck InProgress past a stale threshold.</summary>
public interface IQueueMaintenanceService
{
    /// <remarks>Mirrors the SLA monitor pattern from Approvals/HITL: driven
    /// by an injected clock abstraction so it is testable without real
    /// elapsed time. An item InProgress longer than the threshold is
    /// treated as an abandoned consumer (crashed/killed) and its RetryCount goes
    /// up by one. With retries left (RetryCount + 1 &lt; the queue's MaxRetries)
    /// it goes back to New with its claim and times cleared and "worker stopped"
    /// as the last error, so it is retried automatically. Once retries are used
    /// up it is written Abandoned (EndedAt = now, ExceptionMessage = the reason),
    /// keeping ProcessedByConsumerId/StartedAt so a late Complete/Fail from the
    /// dead worker is refused, and waits for a manual re-queue
    /// (IWorkQueueManagementService.RequeueItemAsync).
    /// The method name predates this change and is kept for API stability.</remarks>
    Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold);
}
