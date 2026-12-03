// File: WorkflowRegistryServiceCollectionExtensions.cs
// The single composition-root entry point the Api and Worker hosts both call, mirroring the
// pattern AgentPlatform.MultiTenancy.Infrastructure's own MultiTenancyServiceCollectionExtensions
// establishes: one method wires every port this component defines to its concrete
// implementation, so Program.cs (the only place allowed to reference this namespace, per the
// Project structure convention) stays a short, declarative list of calls.

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Infrastructure.Background;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Infrastructure.Events;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;

/// <summary>Registers this component's services against an <see cref="IServiceCollection"/>.</summary>
public static class WorkflowRegistryServiceCollectionExtensions
{
    /// <summary>
    /// Registers every port this component defines against its concrete implementation, plus the
    /// EF Core context both the Api and Worker hosts share.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="configuration">Used to resolve the <c>registry.*</c> connection string.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register WorkflowRegistryDbContext against the configured connection string, with
    ///    UseTenantAwareModelCaching() applied alongside UseSqlServer - the required companion
    ///    call TenantQueryFilterExtensions.ApplyTenantFilters' own doc comment demands.
    /// 2. Register TimeProvider.System as the shared clock, injectable for deterministic tests.
    /// 3. Register the three top-level ports (IWorkflowDefinitionStore, IPromotionService,
    ///    ITriggerScheduler) and every port they depend on, against their Infrastructure/
    ///    Application implementations.
    /// 4. Register both ITrigger implementations - this is the one place a new trigger kind's
    ///    registration is added; TriggerSchedulerService itself never changes.
    /// 5. Register the workflow tenant lookup the host's in-process run starter uses. (The trigger scheduler's hosted
    ///    service is registered separately by AddWorkflowRegistryBackgroundServices.)
    /// </remarks>
    public static IServiceCollection AddWorkflowRegistry(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("WorkflowRegistry")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        services.AddDbContext<WorkflowRegistryDbContext>(options =>
        {
            // AddDbContext<TContext> constructs a DbContextOptionsBuilder<TContext> internally
            // and passes it here as its non-generic base type; the cast back is safe and is what
            // lets UseTenantAwareModelCaching<TContext>() (which requires the generic builder,
            // per its own signature) apply here rather than needing a bespoke DbContextOptions
            // factory just for this one call.
            ((DbContextOptionsBuilder<WorkflowRegistryDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });
        services.AddSingleton<TimeProvider>(TimeProvider.System);

        services.AddScoped<IGraphStructuralValidator, DefaultGraphStructuralValidator>();
        services.AddScoped<IWorkflowDefinitionStore, EfWorkflowDefinitionStore>();
        services.AddScoped<IWorkflowVersionCatalog, EfWorkflowVersionCatalog>();
        services.AddScoped<IWorkflowProjectLookup, EfWorkflowProjectLookup>();
        services.AddScoped<IReleaseOverviewReader, EfReleaseOverviewReader>();
        services.AddScoped<IPromotionPolicyProvider, EfPromotionPolicyProvider>();
        // build-simple-approvals: the per-request note a self-promotion marks (shared with the Agent Catalog's registration through TryAdd).
        services.TryAddScoped<AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote>();
        services.AddScoped<IDomainEventPublisher, LoggingDomainEventPublisher>();
        services.AddScoped<IPromotionService, EfPromotionService>();

        // The promotion gate and the Promote panel read agent pins through the Agent Catalog's read contracts
        // (never its tables). Every host that calls AddWorkflowRegistry therefore gets the readers and their SQL
        // stores; TryAdd leaves a host's own fuller catalog registration (the Gateway's AddAgentCatalog) in charge.
        services.TryAddScoped<IAgentCatalogStore>(_ => new SqlAgentCatalogStore(connectionString));
        services.TryAddScoped<IToolCatalogStore>(_ => new SqlToolCatalogStore(connectionString));
        services.TryAddScoped<IAgentCatalogReader, AgentCatalogReader>();
        services.TryAddScoped<IToolCatalogReader, ToolCatalogReader>();
        services.TryAddSingleton<IConnectorAvailabilityReader>(_ => new SqlConnectorAvailabilityReader(connectionString));
        services.AddScoped<IAgentPinResolver, AgentPinResolver>();
        services.AddScoped<IAgentUsageReader, EfAgentUsageReader>();

        services.AddScoped<ITriggerDefinitionRepository, EfTriggerDefinitionRepository>();
        services.AddScoped<ITriggerFireLedger, IdempotentTriggerFireLedger>();
        services.AddScoped<ITrigger, CronTrigger>();
        services.AddScoped<ITrigger, WebhookTrigger>();
        services.AddScoped<ITrigger, QueueTrigger>();
        services.AddScoped<ITriggerScheduler, TriggerSchedulerService>();

        services.AddScoped<ITriggerAdminService, EfTriggerAdminService>();

        // build-queue-consumer: where a Queue trigger's queue and the tenant's concurrency ceiling are read from, and the audit port (a no-op until the host wires the platform audit).
        services.AddSingleton<IQueueTriggerTargets>(_ => new SqlQueueTriggerTargets(connectionString));
        services.TryAddScoped<ITriggerAudit, NoopTriggerAudit>();

        // The tenant of a trigger-fired run is the tenant of the workflow that owns the trigger (see IWorkflowTenantLookup).
        // The IWorkflowRunTrigger that starts the run is registered by the HOST: the Platform API starts runs in process
        // (as the trigger-scheduler service account), so this component no longer ships an HTTP run starter.
        services.AddSingleton<IWorkflowTenantLookup>(_ => new SqlWorkflowTenantLookup(connectionString));

        return services;
    }

    /// <summary>
    /// Registers the trigger scheduler's hosted service (the former Registry Worker), guarded by a SQL lease so only one
    /// Platform API instance polls at a time. Does nothing when <c>BackgroundServices:Enabled</c> is false.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Connection string <c>ConnectionStrings:WorkflowRegistry</c> (the database the scheduler
    /// uses, so the lease lives there), <c>BackgroundServices:TriggerScheduler:PollInterval</c> and the lease timing keys.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return unchanged when background services are switched off for this instance.
    /// 2. Require the registry connection string (no hardcoded fallback: a lease on the wrong database would not exclude anyone).
    /// 3. Register the hosted service as a singleton (so tests and diagnostics can read its leader status) and as an IHostedService.
    /// </remarks>
    public static IServiceCollection AddWorkflowRegistryBackgroundServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.AreBackgroundServicesEnabled())
        {
            return services;
        }

        var connectionString = configuration.GetConnectionString("WorkflowRegistry")
            ?? throw new InvalidOperationException("ConnectionStrings:WorkflowRegistry is required to run the trigger scheduler (its lease lives in that database).");
        var pollInterval = configuration.GetValue<TimeSpan?>("BackgroundServices:TriggerScheduler:PollInterval");

        services.AddCoordinationLeaseTiming(configuration);
        services.AddSingleton(sp => new TriggerSchedulerHostedService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILogger<TriggerSchedulerHostedService>>(),
            new SqlDistributedLeaseFactory(connectionString),
            sp.GetRequiredService<LeaseTimingOptions>(),
            pollInterval));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<TriggerSchedulerHostedService>());
        return services;
    }
}
