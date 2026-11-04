// File: WorkflowDefinitionRecord.cs
// The EF Core-mapped persistence shape for registry.WorkflowDefinitions - deliberately a
// separate type from Domain's WorkflowDefinition entity, not a re-use of it, because this record
// implements AgentPlatform.MultiTenancy.Domain.Interfaces.IHasTenant (carrying a real
// MultiTenancy.Domain.ValueObjects.TenantId), which Domain itself must never reference per the
// Project structure convention's zero-ProjectReference rule for Domain. This is the one table in
// this component's schema that actually carries a TenantId column, so it is the only record type
// here TenantQueryFilterExtensions.ApplyTenantFilters' reflection scan will find and protect with
// a global query filter - every other table's tenant isolation is enforced transitively by always
// resolving through this table first (see WorkflowRegistryDbContext.cs's file header).

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.WorkflowDefinitions</c>.</summary>
public sealed class WorkflowDefinitionRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The workflow's display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description.</summary>
    public string? Description { get; set; }

    /// <summary>The owning <c>projects.Projects.ProjectId</c>, or null for a workflow not grouped
    /// under any project. Added 2026-10-30 (flat project scoping) - see
    /// WorkflowDefinition.cs's (Domain) own header for why this column existed, unused, since
    /// 0014_Projects_SchemaAndTables.sql.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The creating user's id.</summary>
    public Guid CreatedBy { get; set; }

    /// <summary>Creation timestamp, UTC.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the workflow was deleted, UTC, or null while it is live. See
    /// 0027_Registry_WorkflowSoftDelete.sql for why deletion keeps the row.</summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>Who deleted the workflow, or null while it is live.</summary>
    public Guid? DeletedBy { get; set; }
}
