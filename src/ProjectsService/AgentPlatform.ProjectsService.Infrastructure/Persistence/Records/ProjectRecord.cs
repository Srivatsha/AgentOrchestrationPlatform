// File: ProjectRecord.cs
// The EF Core-mapped persistence shape for projects.Projects - deliberately a separate type from
// Domain's Project entity (not a re-use of it), because this record implements
// AgentPlatform.MultiTenancy.Domain.Interfaces.IHasTenant (carrying a real
// MultiTenancy.Domain.ValueObjects.TenantId), which Domain itself must never reference per the
// Project structure convention's zero-ProjectReference rule for Domain. Unlike
// build-approvals-hitl's hitl.ApprovalTasks, this table DOES carry its own TenantId column
// directly (data-model-specification.md §4.1), so - exactly like build-workflow-registry's
// WorkflowDefinitionRecord - this is the one record type in this component's schema
// TenantQueryFilterExtensions.ApplyTenantFilters' reflection scan finds and protects with a real
// global query filter. ProjectMemberRecord (the other table this component owns) carries no
// TenantId column of its own and is instead protected transitively by always resolving through
// this filtered DbSet first - see ProjectsDbContext.cs's header.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>projects.Projects</c>.</summary>
public sealed class ProjectRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>The owning tenant - the real Multi-Tenancy library's value type, which is what
    /// makes this record subject to <c>ApplyTenantFilters</c>' global query filter.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>The project's display name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description.</summary>
    public string? Description { get; set; }

    /// <summary>The <c>ref.ProjectStatusCodes.StatusId</c> this project is currently in.</summary>
    public byte StatusId { get; set; }

    /// <summary>The creating user's id.</summary>
    public Guid CreatedBy { get; set; }

    /// <summary>Creation timestamp, UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
