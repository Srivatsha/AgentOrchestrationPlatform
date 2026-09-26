// File: SlaEscalationRecord.cs
// The EF Core mapped shape of hitl.SlaEscalations (data-model-specification.md §4.4) - a 1:many
// child of ApprovalTaskRecord, written once per resolved escalation recipient when the SLA
// monitor sweep finds a breached, unescalated task (see SlaMonitorSweepService.cs).

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core mapped shape of one row in <c>hitl.SlaEscalations</c>.</summary>
public sealed class SlaEscalationRecord
{
    /// <summary>Primary key.</summary>
    public Guid EscalationId { get; set; }

    /// <summary>FK to <c>hitl.ApprovalTasks</c>.</summary>
    public Guid ApprovalTaskId { get; set; }

    /// <summary>FK to <c>tenancy.Users</c> - who the breach was escalated to.</summary>
    public Guid EscalatedTo { get; set; }

    /// <summary>When the escalation happened.</summary>
    public DateTime EscalatedAt { get; set; }

    /// <summary>A human-readable reason naming the breached deadline.</summary>
    public string Reason { get; set; } = string.Empty;
}
