// File: IQueueMaintenanceService.cs
// Exact signature from component-technical-specification.md §16. A system-level background sweep -
// no ambient tenant, no per-caller queues.manage check (mirroring build-approvals-hitl's
// SlaMonitorSweepService, which is likewise unauthenticated/unauthorized by design: it is invoked
// by this platform's own Worker host on a timer, never by an external caller).

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>Background sweep recovering items stuck InProgress past a stale threshold.</summary>
public interface IQueueMaintenanceService
{
    /// <remarks>Mirrors the SLA monitor pattern from Approvals/HITL: driven
    /// by an injected clock abstraction so it is testable without real
    /// elapsed time. An item InProgress longer than the threshold is
    /// treated as an abandoned consumer (crashed/killed) and requeued
    /// exactly like an explicit FailAsync.</remarks>
    Task RequeueAbandonedItemsAsync(TimeSpan staleThreshold);
}
