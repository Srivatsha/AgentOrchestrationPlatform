// File: WorkflowRefRecords.cs
// Read-only shapes of the two registry tables this component walks to find a run's project:
// registry.WorkflowVersions (version -> workflow) and registry.WorkflowDefinitions (workflow -> project).
// The definition record implements IHasTenant so the real Multi-Tenancy global query filter constrains
// it to the ambient tenant, exactly as the Registry's own mapping does; nothing here is ever written.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>Read-mapped columns of <c>registry.WorkflowVersions</c>.</summary>
public sealed class WorkflowVersionRefRecord
{
    /// <summary>Primary key.</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>The owning workflow definition.</summary>
    public Guid WorkflowId { get; set; }
}

/// <summary>Read-mapped columns of <c>registry.WorkflowDefinitions</c>.</summary>
public sealed class WorkflowDefinitionRefRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>The owning tenant (subject to the tenant query filter).</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The owning project, or null when the workflow belongs to none.</summary>
    public Guid? ProjectId { get; set; }
}
