// File: WorkflowRunRecord.cs
// The EF Core-mapped persistence shape for execution.RunHistory - deliberately a separate type
// from Domain's WorkflowRun entity, not a re-use of it, because this record implements
// AgentPlatform.MultiTenancy.Domain.Interfaces.IHasTenant (carrying a real MultiTenancy.Domain.
// ValueObjects.TenantId), which Domain itself must never reference per the Project structure
// convention's zero-ProjectReference rule. This is the root-of-context table for this component's
// schema (it carries TenantId directly), so it is the table TenantQueryFilterExtensions.
// ApplyTenantFilters' reflection scan finds and protects with a global query filter; its two
// 1:1 child tables (RunInputRecord, RunOutputRecord) are reached only via this record's own
// navigation properties, never a direct DbSet query by RunId alone - the same "resolve through
// the tenant-filtered parent first" pattern component-technical-specification.md §12's own "Known
// limitation" note documents and build-workflow-registry already established for its own child
// tables.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>execution.RunHistory</c>.</summary>
public sealed class WorkflowRunRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid RunId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The promoted workflow version this run executes.</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>The trigger that caused this run, if any.</summary>
    public Guid? TriggerId { get; set; }

    /// <summary>Gets or sets the email intake message the run was started for (build-email-intake Q1), or null.</summary>
    public Guid? IntakeMessageId { get; set; }

    /// <summary>The run this one repeats (<c>execution.RunHistory.RerunOfRunId</c>), if any.</summary>
    public Guid? RerunOfRunId { get; set; }

    /// <summary>The user who started the run (execution.RunHistory.StartedByUserId); null for a trigger run.</summary>
    public Guid? StartedByUserId { get; set; }

    /// <summary>The run's current status code, matching <c>ref.RunStatusCodes</c>.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The Durable Task Framework orchestration instance id this run dispatches under.</summary>
    public string DtfInstanceId { get; set; } = string.Empty;

    /// <summary>When dispatch actually began, if it has.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>When this run reached a terminal status, if it has.</summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>The 1:1 child row holding this run's (potentially large) input payload.</summary>
    public RunInputRecord? Input { get; set; }

    /// <summary>The 1:1 child row holding this run's (potentially large) output payload, once completed.</summary>
    public RunOutputRecord? Output { get; set; }
}
