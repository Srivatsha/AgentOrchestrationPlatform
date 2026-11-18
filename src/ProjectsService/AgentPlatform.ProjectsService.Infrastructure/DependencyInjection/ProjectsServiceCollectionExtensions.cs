// File: ProjectsServiceCollectionExtensions.cs
// The single composition-root entry point a consuming host (e.g. a future Console/Web API project
// that hosts this component's services) calls to wire this chunk in - matching
// AgentPlatform.MultiTenancy's own AddMultiTenancy precedent.
//
// NOT REGISTERED HERE, BY DESIGN: IPermissionChecker. This chunk's own IPermissionChecker.cs is a
// local mirror of build-identity-access-service's canonical interface (see that file's header) -
// no concrete implementation of it ships from this project. The consuming host's own composition
// root MUST register a real IPermissionChecker (from build-identity-access-service once it exists)
// before resolving IProjectMembershipService, or DI will throw at the first resolution attempt
// rather than silently no-op the authorization check.

namespace AgentPlatform.ProjectsService.Infrastructure.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AgentPlatform.MultiTenancy.Infrastructure.Persistence; // for UseTenantAwareModelCaching
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Infrastructure.Context;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

/// <summary>
/// Registers the Projects Service's EF Core context, stores, ambient caller accessor, and
/// application-facing services against an <see cref="IServiceCollection"/>.
/// </summary>
public static class ProjectsServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything this chunk owns except <see cref="IPermissionChecker"/> - see this
    /// file's header for why that one port is deliberately left to the consuming host.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="connectionString">The SQL Server connection string for <c>ProjectsDbContext</c>.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register ProjectsDbContext with UseSqlServer and UseTenantAwareModelCaching - the
    ///    required companion call per TenantQueryFilterExtensions.ApplyTenantFilters' own header,
    ///    without which ProjectRecord's global tenant filter would be baked in for only the first
    ///    tenant ever resolved.
    /// 2. Register the EF-backed IProjectReader/IProjectStore/IProjectMemberStore.
    /// 3. Register the scoped CallerContextAccessor, exposed both as its concrete type (so a
    ///    future hosting middleware can call SetCurrent) and as ICallerContextAccessor.
    /// 4. Register TimeProvider.System and the two Application-layer services
    ///    (ProjectService/ProjectMembershipService) that compose the above.
    /// </remarks>
    /// <summary>
    /// build-admin-users: registers only the single project-access policy, for hosts (the Workflow Registry API) that
    /// enforce project membership without hosting the Projects service itself. The host must also register an adapter
    /// for <see cref="IPermissionChecker"/> backed by the database personas. <see cref="AddProjectsService"/> calls this.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddProjectAccessPolicy(this IServiceCollection services, string connectionString)
    {
        services.AddScoped<IProjectAccessPolicy>(sp => new SqlProjectAccessPolicy(connectionString, sp.GetRequiredService<IPermissionChecker>()));
        return services;
    }

    public static IServiceCollection AddProjectsService(this IServiceCollection services, string connectionString)
    {
        // AddDbContext's own configuration delegate is typed as the non-generic
        // DbContextOptionsBuilder, but UseTenantAwareModelCaching is a generic extension on
        // DbContextOptionsBuilder<TContext> (it must return a type that still chains to
        // DbContextOptions<TContext>) - the explicit cast below is required, matching
        // build-approvals-hitl's own ApprovalsHitlServiceCollectionExtensions.cs precedent for the
        // identical shape.
        services.AddDbContext<ProjectsDbContext>(options =>
        {
            ((DbContextOptionsBuilder<ProjectsDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });

        services.AddScoped<IProjectReader, EfProjectReader>();
        services.AddScoped<IProjectStore, EfProjectStore>();
        services.AddScoped<IProjectMemberStore, EfProjectMemberStore>();

        services.AddProjectAccessPolicy(connectionString);

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IProjectService, ProjectService>();
        services.AddScoped<IProjectMembershipService, ProjectMembershipService>();

        return services;
    }
}
