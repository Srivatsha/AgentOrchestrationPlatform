// File: ISlaEscalationStore.cs
// Persistence port for hitl.SlaEscalations. Kept separate from IApprovalTaskStore (SRP) - see
// this component's ISlaMonitor.cs header for why "cancelling pending escalation notifications on
// resolution" needs no explicit Cancel method here: eligibility for escalation is re-derived from
// hitl.ApprovalTasks.Status = 'Pending' on every sweep, so a task resolved between sweeps is
// silently and correctly excluded from the next one without this store ever being told.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Persistence port for <c>hitl.SlaEscalations</c>.</summary>
public interface ISlaEscalationStore
{
    /// <summary>Records a new escalation row for a breached task.</summary>
    /// <param name="taskId">The breached task.</param>
    /// <param name="escalatedTo">The user the breach was escalated to.</param>
    /// <param name="escalatedAt">When the escalation happened.</param>
    /// <param name="reason">A human-readable reason, e.g. naming the breached SLA deadline.</param>
    Task RecordAsync(ApprovalTaskId taskId, UserId escalatedTo, DateTimeOffset escalatedAt, string reason);
}
