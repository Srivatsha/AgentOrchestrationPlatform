// File: ApprovalTaskRecord.cs
// The EF Core mapped shape of hitl.ApprovalTasks (data-model-specification.md §4.4) - this
// component's own table. Deliberately does NOT implement IHasTenant: this table has no TenantId
// column of its own (it links to a tenant only transitively via RunId -> execution.RunHistory),
// per component-technical-specification.md §12's "Known limitation" note - see
// ApprovalsHitlDbContext.cs's header for the full account of how tenant isolation is enforced
// here instead.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>EF Core mapped shape of one row in <c>hitl.ApprovalTasks</c>.</summary>
public sealed class ApprovalTaskRecord
{
    /// <summary>Primary key.</summary>
    public Guid ApprovalTaskId { get; set; }

    /// <summary>FK to <c>execution.RunHistory</c> - the only path to this row's owning tenant.</summary>
    public Guid RunId { get; set; }

    /// <summary>The graph node that raised this task.</summary>
    public string NodeId { get; set; } = string.Empty;

    /// <summary>One of <c>ref.ApprovalStatusCodes</c>'s values ("Pending"/"Resolved").</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The raw, parseable assignee rule text (see <c>Domain.ValueObjects.AssigneeRule</c>).</summary>
    public string AssigneeRule { get; set; } = string.Empty;

    /// <summary>When the SLA monitor should treat this task as breached if still Pending.</summary>
    public DateTime SlaDeadline { get; set; }

    /// <summary>FK to <c>tenancy.Users</c> - who resolved this task, once resolved.</summary>
    public Guid? ResolvedBy { get; set; }

    /// <summary>"Approved" or "Rejected", once resolved.</summary>
    public string? Decision { get; set; }

    /// <summary>An optional free-text comment recorded at resolution.</summary>
    public string? Comment { get; set; }

    /// <summary>When this task was resolved, once resolved.</summary>
    public DateTime? ResolvedAt { get; set; }

    /// <summary>When this row was created.</summary>
    public DateTime CreatedAt { get; set; }
}
