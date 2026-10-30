// File: ProjectsDbContext.cs
// The single EF Core DbContext for this component, for every table under the projects schema.
//
// TENANT ISOLATION. ProjectRecord carries a real TenantId column and implements IHasTenant, so
// ApplyTenantFilters attaches a real global query filter to it directly - the simplest case the
// Multi-Tenancy library supports, and the one build-workflow-registry's WorkflowDefinitionRecord
// already proved for real. ProjectMemberRecord carries NO TenantId column of its own
// (data-model-specification.md §4.1), so it is NOT IHasTenant and gets no filter of its own;
// EfProjectMemberStore instead resolves the owning ProjectRecord through this context's own
// filtered `Projects` DbSet FIRST, before ever touching a ProjectMembers row by ProjectId - the
// same "resolve through the real, filtered parent" pattern build-approvals-hitl proved for
// ApprovalTasks/RunHistory and build-workflow-registry proved for WorkflowVersions/
// WorkflowDefinitions. This is never a second, hand-rolled tenant-filtering mechanism duplicating
// what the library already does for the one table it can reach.

namespace AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.ProjectsService.Infrastructure.Persistence.Records;

/// <summary>EF Core context for every table this component owns under the <c>projects</c> schema.</summary>
public sealed class ProjectsDbContext : DbContext, IHasTenantContextAccessor
{
    /// <inheritdoc />
    public ITenantContextAccessor TenantContextAccessor { get; }

    /// <summary><c>projects.Projects</c> - owned by this component. The one table protected by a
    /// real global tenant query filter.</summary>
    public DbSet<ProjectRecord> Projects => Set<ProjectRecord>();

    /// <summary><c>projects.ProjectMembers</c> - owned by this component. Protected only
    /// transitively, by always resolving through <see cref="Projects"/> first - see this file's
    /// header.</summary>
    public DbSet<ProjectMemberRecord> ProjectMembers => Set<ProjectMemberRecord>();

    /// <summary>
    /// Creates the context, capturing the ambient tenant accessor both for
    /// <see cref="IHasTenantContextAccessor"/> (required by
    /// <c>TenantAwareModelCachingExtensions.UseTenantAwareModelCaching</c>) and to build the
    /// global query filter in <see cref="OnModelCreating"/>.
    /// </summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> and
    /// <c>UseTenantAwareModelCaching</c> at the composition root.</param>
    /// <param name="tenantContextAccessor">The ambient tenant accessor.</param>
    public ProjectsDbContext(DbContextOptions<ProjectsDbContext> options, ITenantContextAccessor tenantContextAccessor)
        : base(options)
    {
        TenantContextAccessor = tenantContextAccessor;
    }

    /// <summary>
    /// Applies every entity configuration and the Multi-Tenancy library's global tenant filter.
    /// </summary>
    /// <param name="modelBuilder">The model builder EF Core provides.</param>
    /// <remarks>
    /// Steps:
    /// 1. Apply every IEntityTypeConfiguration in this assembly.
    /// 2. Call ApplyTenantFilters, which walks the now-configured model for every IHasTenant
    ///    entity type (here: only ProjectRecord) and attaches the real Multi-Tenancy library's
    ///    global query filter to it - never a locally-reimplemented equivalent.
    /// </remarks>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new ProjectRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ProjectMemberRecordConfiguration());

        modelBuilder.ApplyTenantFilters(TenantContextAccessor);
    }
}
