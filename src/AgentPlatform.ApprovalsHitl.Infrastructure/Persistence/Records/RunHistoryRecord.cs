// File: RunHistoryRecord.cs
// The read-mapped shape of the columns this component needs from execution.RunHistory
// (data-model-specification.md §4.3) - a root-of-context table this component does not own but
// must read through, per component-technical-specification.md §12's "Known limitation" note:
// hitl.ApprovalTasks has no TenantId column of its own, so tenant isolation for it is enforced by
// always resolving THIS record first, through the real Multi-Tenancy library's global query
// filter, before ever touching an ApprovalTasks row by RunId - exactly the pattern
// WorkflowRegistryDbContext already proved for WorkflowVersions via WorkflowDefinitions.
//
// This is the primary entity type in this component that implements IHasTenant (WorkflowDefinitionRefRecord is the second, read-only), and therefore the
// only one ApplyTenantFilters ever attaches a filter to (see ApprovalsHitlDbContext.cs). The SLA
// monitor sweep (a system-level job with no ambient tenant) reads this same DbSet with an explicit,
// marker-commented IgnoreQueryFilters() call - see EfApprovalTaskStore.GetOwningTenantIdAsync.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Read-mapped shape of the columns this component needs from <c>execution.RunHistory</c>.</summary>
public sealed class RunHistoryRecord : IHasTenant
{
    /// <summary>Primary key - the run's own identifier.</summary>
    public Guid RunId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter, matching
    /// <c>WorkflowDefinitionRecord</c>'s identical shape in build-workflow-registry.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The workflow version the run executes (used to resolve the run's project).</summary>
    public Guid WorkflowVersionId { get; set; }
}
