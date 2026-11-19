// File: RunnerAuditServiceCollectionExtensions.cs
// Registers the Runner's pieces of the shared platform audit (build-connector-credentials part 1b): its event type and the secret-delivery audit helper.
// The Worker's Program.cs calls AddPlatformAuditing (shared audit component, its own database connection) first, then this.

namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Domain;

using Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Runner's audit pieces.</summary>
public static class RunnerAuditServiceCollectionExtensions
{
    /// <summary>Registers the Runner's event type and the delivery audit helper (the host must also call AddPlatformAuditing).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddRunnerAuditing(this IServiceCollection services)
    {
        services.AddSingleton<IAuditEventTypeProvider, RunnerAuditEventTypes>();
        services.AddSingleton<IConnectorSecretDeliveryAudit, ConnectorSecretDeliveryAudit>();
        services.AddSingleton<IConnectorFetchAudit, ConnectorFetchAudit>();
        return services;
    }
}
