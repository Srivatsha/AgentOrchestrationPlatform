// File: IQueueMaintenanceService.cs
// Signature from component-technical-specification.md §16. A system-level background sweep -
// no ambient tenant, no per-caller queues.manage check (mirroring build-approvals-hitl's
// SlaMonitorSweepService, which is likewise unauthenticated/unauthorized by design: it is invoked
// by this platform's own Worker host on a timer, never by an external caller).
// Changed 2026-11 (build-queue-operations, owner decision 2026-11-07): the sweep now marks a stale
// claim Abandoned instead of requeueing it; see the remarks below.

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Background sweep recovering items stuck InProgress past a stale threshold.</summary>
public interface IQueueMaintenanceService
{
    /// <remarks>Mirrors the SLA monitor pattern from Approvals/HITL: driven
    /// by an injected clock abstraction so it is testable without real
    /// elapsed time. An item InProgress longer than the threshold is
    /// treated as an abandoned consumer (crashed/killed) and written as
    /// Abandoned (RetryCount + 1, EndedAt = now, ExceptionMessage = the reason),
    /// keeping ProcessedByConsumerId/StartedAt so a late Complete/Fail from the
    /// dead worker is refused. It is not retried automatically: an Abandoned
    /// item waits for a manual re-queue (IWorkQueueManagementService.RequeueItemAsync).
    /// The method name predates this change and is kept for API stability.</remarks>
    Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold);
}
