// File: ApprovalsHitlServiceCollectionExtensions.cs
// The single composition-root entry point the Api and Worker hosts both call, mirroring
// build-workflow-registry's WorkflowRegistryServiceCollectionExtensions precedent - one method
// wires every port this component defines to its concrete implementation, so each host's
// Program.cs (the only place allowed to reference this namespace, per the Project structure
// convention) stays a short, declarative list of calls.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
}
