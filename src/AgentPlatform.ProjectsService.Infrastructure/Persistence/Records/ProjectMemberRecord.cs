// File: ProjectMemberRecord.cs
// The EF Core-mapped persistence shape for projects.ProjectMembers. Carries no TenantId column
// (data-model-specification.md §4.1's own DDL) and does NOT implement IHasTenant - tenant
// isolation for this table is enforced transitively by every EfProjectMemberStore method
// resolving the owning ProjectRecord through the real, filtered Projects DbSet first. See
// ProjectsDbContext.cs's header for the full account, mirroring build-approvals-hitl's identical
// ApprovalTasks/RunHistory pattern.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>projects.ProjectMembers</c>.</summary>
public sealed class ProjectMemberRecord
{
    /// <summary>Part of the composite primary key - the project this grant applies to.</summary>
    public Guid ProjectId { get; set; }

    /// <summary>Part of the composite primary key - the granted user.</summary>
    public Guid UserId { get; set; }

    /// <summary>The persona (<c>tenancy.Roles.RoleId</c>) this grant carries.</summary>
    public Guid RoleId { get; set; }

    /// <summary>When this grant was added (or last re-granted).</summary>
    public DateTime AddedAt { get; set; }
}
