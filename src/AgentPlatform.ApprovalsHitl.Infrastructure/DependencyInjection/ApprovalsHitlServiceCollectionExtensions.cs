// File: ApprovalsHitlServiceCollectionExtensions.cs
// The single composition-root entry point the Api and Worker hosts both call, mirroring
// build-workflow-registry's WorkflowRegistryServiceCollectionExtensions precedent - one method
// wires every port this component defines to its concrete implementation, so each host's
// Program.cs (the only place allowed to reference this namespace, per the Project structure
// convention) stays a short, declarative list of calls.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.DependencyInjection;

using DurableTask.Core;
using DurableTask.SqlServer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using AgentPlatform.ApprovalsHitl.Infrastructure.Background;
using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

/// <summary>Registers this component's services against an <see cref="IServiceCollection"/>.</summary>
public static class ApprovalsHitlServiceCollectionExtensions
{
    /// <summary>
    /// Registers every port this component defines against its concrete implementation, plus the
    /// EF Core context both the Api and Worker hosts share.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="configuration">Used to resolve the <c>hitl.*</c> connection string, <see cref="ApprovalsHitlOptions"/>, and <see cref="SmtpEmailOptions"/>.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register ApprovalsHitlDbContext against the configured connection string, with
    ///    UseTenantAwareModelCaching() applied alongside UseSqlServer - required alongside
    ///    ApplyTenantFilters, per that extension's own doc comment.
    /// 2. Register TimeProvider.System as the shared clock, injectable for deterministic tests.
    /// 3. Register every port against its EF Core/real-external-service implementation.
    /// 4. Register the real SMTP transport/channel and bind its options.
    /// 5. Register a process-lifetime singleton InMemoryWorkflowEventPublisher - see that class's
    ///    own header for why a singleton is correct here (its recorded events must be visible to
    ///    whichever caller later asserts on them, spanning the whole process, not one scope).
    /// </remarks>
    public static IServiceCollection AddApprovalsHitl(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ApprovalsHitl")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        services.AddDbContext<ApprovalsHitlDbContext>(options =>
        {
            ((DbContextOptionsBuilder<ApprovalsHitlDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });
        services.AddSingleton<TimeProvider>(TimeProvider.System);

        // Fail-closed default (only workflows with no project are visible); the Api host replaces this with the
        // adapter over the shared IProjectAccessPolicy.
        services.TryAddScoped<IApprovalProjectAccess, NoProjectAccess>();
        services.AddScoped<IApprovalTaskStore, EfApprovalTaskStore>();
        services.AddScoped<IApprovalTaskQuery, EfApprovalTaskQuery>();
        services.AddScoped<IApprovalNotificationLogStore, EfApprovalNotificationLogStore>();
        services.AddScoped<ISlaEscalationStore, EfSlaEscalationStore>();
        services.AddScoped<IAssigneeResolutionService, EfAssigneeResolutionService>();
        services.AddScoped<IApprovalAuthorizationService, ApprovalAuthorizationService>();
        services.AddScoped<INotificationDispatcher, NotificationDispatcher>();
        services.AddScoped<IApprovalTaskService, ApprovalTaskService>();
        services.AddScoped<ISlaMonitor, SlaMonitorSweepService>();

        services.Configure<ApprovalsHitlOptions>(configuration.GetSection(ApprovalsHitlOptions.SectionName));

        services.Configure<SmtpEmailOptions>(configuration.GetSection(SmtpEmailOptions.SectionName));
        services.AddSingleton<ISmtpMailTransport>(sp =>
        {
            var smtpOptions = configuration.GetSection(SmtpEmailOptions.SectionName).Get<SmtpEmailOptions>() ?? new SmtpEmailOptions();
            return new SmtpMailTransport(smtpOptions.Host, smtpOptions.Port);
        });
        services.AddScoped<INotificationChannel, SmtpEmailNotificationChannel>();

        services.AddSingleton<InMemoryWorkflowEventPublisher>();
        services.AddSingleton<IWorkflowEventPublisher>(sp => sp.GetRequiredService<InMemoryWorkflowEventPublisher>());

        return services;
    }

    /// <summary>
    /// Replaces the in-memory event publisher with the real Durable Task one, over the same task hub
    /// the Agent Runner worker claims work from (<c>DurableTask:TaskHubName</c> / <c>DurableTask:SchemaName</c>).
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Supplies the connection string and task hub settings.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Called only by the Api composition root (not by <see cref="AddApprovalsHitl"/>), so unit and
    /// store-level tests that build the services without a task hub keep the in-memory publisher.
    /// </remarks>
    public static IServiceCollection AddApprovalsHitlDurableTaskPublisher(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ApprovalsHitl")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";
        var taskHub = configuration["DurableTask:TaskHubName"] ?? "AgentPlatform";
        var schema = configuration["DurableTask:SchemaName"] ?? "dt";

        services.AddSingleton(_ => new SqlOrchestrationService(new SqlOrchestrationServiceSettings(connectionString, taskHub, schema)));
        services.AddSingleton<IOrchestrationServiceClient>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        services.AddSingleton(sp => new TaskHubClient(sp.GetRequiredService<IOrchestrationServiceClient>()));
        services.AddSingleton<IWorkflowEventPublisher, DurableTaskApprovalEventPublisher>();
        return services;
    }

    /// <summary>
    /// Registers the SLA escalation sweep's hosted service (the former Approvals Worker), guarded by a SQL lease so only one
    /// Platform API instance sweeps at a time. Does nothing when <c>BackgroundServices:Enabled</c> is false.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Connection string <c>ConnectionStrings:ApprovalsHitl</c> (the database the sweep uses, so the
    /// lease lives there), <c>BackgroundServices:SlaMonitor:SweepInterval</c> and the lease timing keys.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return unchanged when background services are switched off for this instance.
    /// 2. Require the approvals connection string (no hardcoded fallback).
    /// 3. Register the hosted service as a singleton (readable leader status) and as an IHostedService.
    /// </remarks>
    public static IServiceCollection AddApprovalsHitlBackgroundServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.AreBackgroundServicesEnabled())
        {
            return services;
        }

        var connectionString = configuration.GetConnectionString("ApprovalsHitl")
            ?? throw new InvalidOperationException("ConnectionStrings:ApprovalsHitl is required to run the SLA monitor (its lease lives in that database).");
        var sweepInterval = configuration.GetValue<TimeSpan?>("BackgroundServices:SlaMonitor:SweepInterval");

        services.AddCoordinationLeaseTiming(configuration);
        services.AddSingleton(sp => new SlaMonitorHostedService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILogger<SlaMonitorHostedService>>(),
            new SqlDistributedLeaseFactory(connectionString),
            sp.GetRequiredService<LeaseTimingOptions>(),
            sweepInterval));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<SlaMonitorHostedService>());
        return services;
    }
}
