// File: IdentityAccessDbContext.cs
// The single EF Core DbContext for this component: tenancy.Permissions/RolePermissions (owned by
// this component) plus tenancy.Roles/TenantUserRoles (owned by build-multitenancy-library, read and
// written here for attaching grants and recording/removing assignments respectively).
//
// NO AMBIENT TENANT, NO GLOBAL QUERY FILTER - A DELIBERATE DEPARTURE FROM EVERY OTHER COMPONENT'S
// OWN DbContext PRECEDENT, AND WHY IT IS CORRECT HERE. Every other component's own DbContext
// (ApprovalsHitlDbContext, ProjectsDbContext, ...) implements IHasTenantContextAccessor and calls
// ApplyTenantFilters, because their own request-scoped callers operate within one ambient tenant at
// a time. This component's public contracts (component-technical-specification.md §18:
// IPermissionChecker.HasPermissionAsync, IPersonaAssignmentService.AssignAsync/RevokeAsync/
// ListAssignedAsync, IPersonaCatalog.ListPersonasAsync) all take TenantId as an EXPLICIT method
// parameter instead - there is no ambient tenant to filter by, and attaching one would actively
// break the explicit-parameter contract (a caller passing a tenantId different from "the ambient
// one" would be silently overridden by a filter, rather than served the tenant they actually asked
// about). This mirrors a pattern already proven correct for these EXACT SAME tenancy.* tables:
// build-approvals-hitl's own EfAssigneeResolutionService resolves tenancy.Roles/TenantUserRoles
// membership "always... against an EXPLICIT tenantId parameter (never the ambient accessor)"
// (ApprovalsHitlDbContext.cs's own header) for the identical reason - assignee resolution is called
// from both a request-scoped caller and a tenant-free background sweep. This component's callers
// are symmetric: every method already knows exactly which tenant it means, by parameter, every time.
//
// Consequently: no ProjectReference to AgentPlatform.MultiTenancy anywhere in this chunk (see the
// .csproj header), and no UseTenantAwareModelCaching call in this DbContext's DI registration - that
// extension exists specifically to fix a model-cache hazard caused by baking an ambient tenant value
// into a compiled query filter, which this DbContext never does.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence.EntityConfigurations;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>EF Core context for every table this component owns, plus the <c>tenancy.Roles</c>/
/// <c>tenancy.TenantUserRoles</c> tables it extends. See this file's header for why no global
/// tenant query filter is attached to any of them.</summary>
public sealed class IdentityAccessDbContext : DbContext
{
    /// <summary><c>tenancy.Roles</c> - owned by build-multitenancy-library; read here to resolve a
    /// persona's Name/RoleId, and to attach RolePermissions grants (never inserted/renamed here
    /// except the one, migration-time "Project Owner" row).</summary>
    public DbSet<RoleRecord> Roles => Set<RoleRecord>();

    /// <summary><c>tenancy.Permissions</c> - owned by this component.</summary>
    public DbSet<PermissionRecord> Permissions => Set<PermissionRecord>();

    /// <summary><c>tenancy.RolePermissions</c> - owned by this component.</summary>
    public DbSet<RolePermissionRecord> RolePermissions => Set<RolePermissionRecord>();

    /// <summary><c>tenancy.TenantUserRoles</c> - owned by build-multitenancy-library; this
    /// component is the sole writer of new rows going forward (<see cref="EfPersonaAssignmentStore"/>).</summary>
    public DbSet<TenantUserRoleRecord> TenantUserRoles => Set<TenantUserRoleRecord>();

    /// <summary><c>tenancy.ServiceAccounts</c> (migration 0040): registered service callers.</summary>
    public DbSet<ServiceAccountRecord> ServiceAccounts => Set<ServiceAccountRecord>();

    /// <summary><c>tenancy.ServiceAccountPermissions</c> (migration 0040): the service permission sets.</summary>
    public DbSet<ServiceAccountPermissionRecord> ServiceAccountPermissions => Set<ServiceAccountPermissionRecord>();

    /// <summary>Creates the context.</summary>
    /// <param name="options">EF Core context options, configured with <c>UseSqlServer</c> at the
    /// composition root.</param>
    public IdentityAccessDbContext(DbContextOptions<IdentityAccessDbContext> options)
        : base(options)
    {
    }

    /// <summary>Applies every entity configuration in this assembly.</summary>
    /// <param name="modelBuilder">The model builder EF Core provides.</param>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.ApplyConfiguration(new RoleRecordConfiguration());
        modelBuilder.ApplyConfiguration(new PermissionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new RolePermissionRecordConfiguration());
        modelBuilder.ApplyConfiguration(new TenantUserRoleRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceAccountRecordConfiguration());
        modelBuilder.ApplyConfiguration(new ServiceAccountPermissionRecordConfiguration());
    }
}
