// File: RunnerAuditServiceCollectionExtensions.cs
// Registers the Runner's pieces of the shared platform audit (build-connector-credentials part 1b): its event type and the secret-delivery audit helper.
// The Worker's Program.cs calls AddPlatformAuditing (shared audit component, its own database connection) first, then this.

namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.Audit.Domain;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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

        // build-browser-engine: the Browser engine's audit events (BE-C56). Registered in a way that holds whichever of this call and AddBrowserEngine comes first: the engine's
        // own logging fallback is TryAdd, and any earlier registration of the seam is removed here.
        services.AddSingleton<IAuditEventTypeProvider, BrowserAuditEventTypes>();
        services.RemoveAll<AgentPlatform.BrowserEngine.Application.Sessions.IBrowserSessionAudit>();
        services.AddSingleton<AgentPlatform.BrowserEngine.Application.Sessions.IBrowserSessionAudit, RunnerBrowserAudit>();
        return services;
    }
}
