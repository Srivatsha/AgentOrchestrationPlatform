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
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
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
    /// <param name="configuration">Used to resolve the <c>registry.*</c> connection string and
    /// <see cref="WorkflowRunTriggerOptions"/>.</param>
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
    /// 5. Register the named HttpClient HttpWorkflowRunTrigger uses, and bind
    ///    WorkflowRunTriggerOptions from configuration.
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
        services.AddScoped<IDomainEventPublisher, LoggingDomainEventPublisher>();
        services.AddScoped<IPromotionService, EfPromotionService>();

        // The promotion gate and the Promote panel read agent pins through the Agent Catalog's read contracts
        // (never its tables). Every host that calls AddWorkflowRegistry therefore gets the readers and their SQL
        // stores; TryAdd leaves a host's own fuller catalog registration (the Gateway's AddAgentCatalog) in charge.
        services.TryAddScoped<IAgentCatalogStore>(_ => new SqlAgentCatalogStore(connectionString));
        services.TryAddScoped<IToolCatalogStore>(_ => new SqlToolCatalogStore(connectionString));
        services.TryAddScoped<IAgentCatalogReader, AgentCatalogReader>();
        services.TryAddScoped<IToolCatalogReader, ToolCatalogReader>();
        services.AddScoped<IAgentPinResolver, AgentPinResolver>();

        services.AddScoped<ITriggerDefinitionRepository, EfTriggerDefinitionRepository>();
        services.AddScoped<ITriggerFireLedger, IdempotentTriggerFireLedger>();
        services.AddScoped<ITrigger, CronTrigger>();
        services.AddScoped<ITrigger, WebhookTrigger>();
        services.AddScoped<ITriggerScheduler, TriggerSchedulerService>();

        services.AddScoped<ITriggerAdminService, EfTriggerAdminService>();

        services.Configure<WorkflowRunTriggerOptions>(configuration.GetSection(WorkflowRunTriggerOptions.SectionName));
        // Trigger-initiated runs authenticate to the Gateway with a short-lived token signed by the
        // platform's one shared Jwt key (see ServiceTokenIssuer's header).
        services.Configure<ServiceTokenOptions>(configuration.GetSection(ServiceTokenOptions.SectionName));
        services.AddSingleton<ServiceTokenIssuer>();
        services.AddSingleton<IWorkflowTenantLookup>(_ => new SqlWorkflowTenantLookup(connectionString));
        services.AddHttpClient<IWorkflowRunTrigger, HttpWorkflowRunTrigger>();

        return services;
    }
}
