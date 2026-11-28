// File: QueuesServiceCollectionExtensions.cs
// The single composition-root entry point a consuming host calls to wire this chunk in - matching
// build-projects-service's own ProjectsServiceCollectionExtensions.cs precedent.
//
// NOT REGISTERED HERE, BY DESIGN: IPermissionChecker. This chunk's own IPermissionChecker.cs is a
// local mirror of build-identity-access-service's canonical interface (see that file's header) - no
// concrete implementation of it ships from this project. The consuming host's own composition root
// MUST register a real IPermissionChecker before resolving IQueueWriter/IQueueConsumer, or DI will
// throw at the first resolution attempt rather than silently no-op the authorization check.

namespace AgentPlatform.QueuesService.Infrastructure.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using AgentPlatform.MultiTenancy.Infrastructure.Persistence; // for UseTenantAwareModelCaching
using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Infrastructure.Context;
using AgentPlatform.QueuesService.Infrastructure.Persistence;

/// <summary>
/// Registers the Work Queues Service's EF Core context, ambient caller accessor, and
/// <see cref="IQueueWriter"/>/<see cref="IQueueConsumer"/>/<see cref="IQueueMaintenanceService"/>
/// implementations against an <see cref="IServiceCollection"/>.
/// </summary>
public static class QueuesServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything this chunk owns except <see cref="IPermissionChecker"/> - see this
    /// file's header for why that one port is deliberately left to the consuming host.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="connectionString">The SQL Server connection string for <c>QueuesDbContext</c>.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register QueuesDbContext with UseSqlServer and UseTenantAwareModelCaching - the required
    ///    companion call per TenantQueryFilterExtensions.ApplyTenantFilters' own header, without
    ///    which WorkQueueRecord's global tenant filter would be baked in for only the first tenant
    ///    ever resolved.
    /// 2. Register the scoped CallerContextAccessor, exposed both as its concrete type (so a future
    ///    hosting middleware can call SetCurrent) and as ICallerContextAccessor.
    /// 3. Register TimeProvider.System and the three EF-backed services this chunk owns.
    /// </remarks>
    public static IServiceCollection AddQueuesService(this IServiceCollection services, string connectionString)
    {
        // AddDbContext's own configuration delegate is typed as the non-generic
        // DbContextOptionsBuilder, but UseTenantAwareModelCaching is a generic extension on
        // DbContextOptionsBuilder<TContext> - the explicit cast below is required, matching
        // build-projects-service's own ProjectsServiceCollectionExtensions.cs precedent for the
        // identical shape.
        services.AddDbContext<QueuesDbContext>(options =>
        {
            ((DbContextOptionsBuilder<QueuesDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IQueueWriter, EfQueueWriter>();
        services.AddScoped<EfQueueConsumer>();
        services.AddScoped<IQueueConsumer>(sp => sp.GetRequiredService<EfQueueConsumer>());
        services.AddScoped<IQueueConsumerOperations>(sp => sp.GetRequiredService<EfQueueConsumer>());
        services.AddScoped<EfQueueMaintenanceService>();
        services.AddScoped<IQueueMaintenanceService>(sp => sp.GetRequiredService<EfQueueMaintenanceService>());
        services.AddScoped<IQueueStaleClaimRecovery>(sp => sp.GetRequiredService<EfQueueMaintenanceService>());
        services.AddScoped<IWorkQueueManagementService, EfWorkQueueManagementService>();
        services.AddScoped<IQueueItemExporter, EfQueueItemExporter>(); // build-queue-dispatch: CSV export of a queue's items

        // build-queue-consumer: the item-to-run link (system-level raw SQL; its tenant comes from each item's own queue row).
        services.AddScoped<IQueueRunLinkStore>(sp => new SqlQueueRunLinkStore(connectionString, sp.GetRequiredService<TimeProvider>()));

        return services;
    }

    /// <summary>
    /// Registers queue dispatch (build-queue-dispatch): the scope reader, the store and the service behind the two internal routes. The audit port
    /// (<see cref="IQueueDispatchAudit"/>) and <see cref="IRunProjectValidator"/> are the host's. Called by the Platform API's composition root only.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolves the platform connection string lazily (after the vault overlay).</param>
    /// <param name="options">The lower-only caps (validated here).</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddQueueDispatch(this IServiceCollection services, Func<IServiceProvider, string> connectionString, QueueDispatchOptions options)
    {
        options.Validate();
        services.AddSingleton(options);
        services.AddScoped<IRunQueueScopeReader>(sp => new SqlRunQueueScopeReader(connectionString(sp)));
        services.AddScoped<IRunQueueDispatchStore>(sp => new SqlRunQueueDispatchStore(connectionString(sp), sp.GetRequiredService<ILogger<SqlRunQueueDispatchStore>>()));
        services.AddScoped<IRunQueueDispatchService, RunQueueDispatchService>();
        return services;
    }
}
