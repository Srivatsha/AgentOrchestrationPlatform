// File: IdentityAccessServiceCollectionExtensions.cs
// The single composition-root entry point a consuming host calls to wire this chunk in - matching
// AgentPlatform.MultiTenancy's AddMultiTenancy / build-projects-service's AddProjectsService
// precedent. UNLIKE AddProjectsService, this registers a REAL IPermissionChecker: this chunk is
// its canonical owner, not a consumer waiting on a sibling.

namespace AgentPlatform.IdentityAccess.Infrastructure.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Services;
using AgentPlatform.IdentityAccess.Infrastructure.Context;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

/// <summary>
/// Registers the Identity &amp; Access Service's EF Core context, stores, ambient caller accessor,
/// and application-facing services against an <see cref="IServiceCollection"/>.
/// </summary>
public static class IdentityAccessServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything this chunk owns, including the canonical <see cref="IPermissionChecker"/>
    /// every other service's composition root is expected to resolve (component spec §18's
    /// "platform's single authorization seam going forward").
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="connectionString">The SQL Server connection string for <c>IdentityAccessDbContext</c>.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register IdentityAccessDbContext with UseSqlServer only - no
    ///    UseTenantAwareModelCaching companion call, since this DbContext attaches no ambient-tenant
    ///    global query filter (see that file's own header for why).
    /// 2. Register the EF-backed IPersonaDefinitionReader/IPersonaAssignmentStore.
    /// 3. Register EfPermissionChecker as IPermissionChecker SCOPED - this lifetime IS the
    ///    correctness guarantee for its per-request cache (see EfPermissionChecker.cs's header);
    ///    registering it any other lifetime would silently break the "never cross-request" rule.
    /// 4. Register the scoped CallerContextAccessor, exposed both as its concrete type (so a future
    ///    hosting middleware can call SetCurrent) and as ICallerContextAccessor.
    /// 5. Register the two Application-layer services (PersonaCatalog/PersonaAssignmentService)
    ///    that compose the above.
    /// </remarks>
    public static IServiceCollection AddIdentityAccess(this IServiceCollection services, string connectionString)
    {
        services.AddDbContext<IdentityAccessDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IPersonaDefinitionReader, EfPersonaDefinitionReader>();
        services.AddScoped<IPersonaAssignmentStore, EfPersonaAssignmentStore>();

        // SCOPED is load-bearing - see this method's own remarks and EfPermissionChecker.cs's header.
        services.AddScoped<IPermissionChecker, EfPermissionChecker>();

        // build-platform-api-consolidation: principal kinds. One principal-aware checker (personas for users,
        // the service permission set for services) and the registered-service-account lookup. Scoped: per-request caches.
        services.AddScoped<IPrincipalPermissionChecker, PrincipalPermissionChecker>();
        services.AddScoped<IServiceAccountReader, EfServiceAccountReader>();

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddScoped<IPersonaCatalog, PersonaCatalog>();
        services.AddScoped<IPersonaAssignmentService, PersonaAssignmentService>();

        // build-admin-users: the Admin-only user directory (email and personas) and persona holders.
        services.AddScoped<ITenantUserAdminReader, EfTenantUserAdminReader>();
        services.AddScoped<ITenantUserAdminService, TenantUserAdminService>();

        return services;
    }
}
