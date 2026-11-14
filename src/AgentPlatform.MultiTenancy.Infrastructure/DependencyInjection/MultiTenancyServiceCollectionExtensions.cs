// File: MultiTenancyServiceCollectionExtensions.cs
// The single composition-root entry point every consuming service calls to wire this library
// in - "any service's DbContext calls in one line" (this chunk's Deliverables) is mirrored here
// for service registration: one AddMultiTenancy call, plus one UseTenantResolution call on the
// app pipeline (see MultiTenancyApplicationBuilderExtensions in this same folder). Resolution
// strategy order is fixed here, not left for a consuming service to reorder per-request: DI's
// IEnumerable<T> resolution is documented to return registrations in registration order, so
// AddMultiTenancy registering ClaimBasedTenantResolutionStrategy first, with any later
// AddTenantResolutionStrategy<T>() call appending after it, is what makes "claim first" durable
// rather than incidental.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Infrastructure.Middleware;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Infrastructure.Resolution;

namespace AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;

/// <summary>
/// Registers the Multi-Tenancy library's services against an <see cref="IServiceCollection"/>.
/// </summary>
public static class MultiTenancyServiceCollectionExtensions
{
    /// <summary>
    /// Registers tenant resolution, the ambient tenant context accessor, and the quota-check
    /// service. This is the one call a consuming service's <c>Program.cs</c> makes to adopt this
    /// library.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="tenancyConnectionString">
    /// The SQL Server connection string used only to read <c>tenancy.TenantQuotas</c> - per this
    /// chunk's Do-not list, this library never writes to or reads any other table through this
    /// connection.
    /// </param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register the scoped TenantContextAccessor, exposed both as its concrete type
    ///    (so the middleware can call the internal SetCurrent) and as ITenantContextAccessor
    ///    (so consuming code depends on the port, not the concrete type - DIP).
    /// 2. Register ClaimBasedTenantResolutionStrategy as the first (and, until a consuming
    ///    service calls AddTenantResolutionStrategy, only) entry in the ordered
    ///    ITenantResolutionStrategy pipeline. Registration order here IS the documented
    ///    resolution order: claim-based first, per the Security checklist's "resolution
    ///    strategy order is fixed and documented" requirement.
    /// 3. Register TenantQuotaDbContext against the given connection string and
    ///    ITenantQuotaService over it.
    /// </remarks>
    public static IServiceCollection AddMultiTenancy(this IServiceCollection services, string tenancyConnectionString)
    {
        services.AddScoped<TenantContextAccessor>();
        services.AddScoped<ITenantContextAccessor>(sp => sp.GetRequiredService<TenantContextAccessor>());
        services.AddSingleton<ITenantScopeRunner, TenantScopeRunner>();

        services.AddSingleton<ITenantResolutionStrategy, ClaimBasedTenantResolutionStrategy>();

        services.AddDbContext<TenantQuotaDbContext>(options => options.UseSqlServer(tenancyConnectionString));
        services.AddScoped<ITenantQuotaService, TenantQuotaService>();

        return services;
    }

    /// <summary>
    /// Appends an additional <see cref="ITenantResolutionStrategy"/> to the end of the
    /// resolution pipeline, tried only after every previously registered strategy - including
    /// the claim-based strategy <see cref="AddMultiTenancy"/> always registers first. This is
    /// the pipeline's designed extension point (OCP) for a future subdomain- or header-based
    /// strategy; it cannot be used to move a later strategy ahead of an earlier one.
    /// </summary>
    /// <typeparam name="TStrategy">The strategy implementation to append.</typeparam>
    /// <param name="services">The service collection to register against.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    public static IServiceCollection AddTenantResolutionStrategy<TStrategy>(this IServiceCollection services)
        where TStrategy : class, ITenantResolutionStrategy
    {
        services.AddSingleton<ITenantResolutionStrategy, TStrategy>();
        return services;
    }
}
