// File: IApprovalEscalationAudit.cs
// The Approvals component's audit port for the SLA escalation sweep (build-platform-audit; threat note T10 and section 6). The sweep runs as a background
// service of the Platform API under a SQL lease, outside any HTTP request, so it records each escalation through this port; the host implements it over
// the shared audit writer (system principal, best effort: a failure is logged by the adapter and never stops the sweep). Ids and counts only.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

/// <summary>Records SLA escalations in the platform audit trail.</summary>
public interface IApprovalEscalationAudit
{
    /// <summary>Records that an overdue task was escalated (or could not be: no administrator), best effort.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="taskId">The task.</param>
    /// <param name="recipients">How many administrators were notified.</param>
    /// <param name="reasonCode">Null when escalated; a fixed code (for example NO_ADMINISTRATOR) otherwise.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task; never throws for a store failure.</returns>
    Task RecordEscalationAsync(Guid tenantId, Guid runId, Guid taskId, int recipients, string? reasonCode, CancellationToken cancellationToken);
}
