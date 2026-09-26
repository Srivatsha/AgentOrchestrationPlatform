// File: ISlaMonitor.cs
// The third SRP collaborator component-technical-specification.md §5 names alongside
// IApprovalTaskStore/INotificationDispatcher. RunSweepAsync is the one method the SLA-monitor
// hosted service (Worker/SlaMonitorHostedService.cs) calls on a fixed interval; all of the actual
// breach-detection/escalation logic lives in SlaMonitorSweepService (Application/Services), which
// takes an injected TimeProvider precisely so this chunk's own Definition of Done item - "SLA
// monitor tested with a fake clock, not real elapsed time" - can be satisfied by constructing the
// service against a fake clock and asserting on RunSweepAsync's return value, with no real Task.Delay
// or wall-clock wait anywhere in the test.
//
// "Cancelling pending escalation notifications on resolution" (Deliverables) needs no explicit
// method here - see ISlaEscalationStore.cs's header for why eligibility is re-derived, not
// tracked, on every sweep.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

/// <summary>Detects SLA-breached Pending tasks and escalates them.</summary>
public interface ISlaMonitor
{
    /// <summary>
    /// Runs one sweep: finds every still-Pending, not-yet-escalated task whose SLA deadline has
    /// passed, escalates each one, and returns how many were escalated.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of tasks escalated in this sweep.</returns>
    Task<int> RunSweepAsync(CancellationToken cancellationToken);
}
