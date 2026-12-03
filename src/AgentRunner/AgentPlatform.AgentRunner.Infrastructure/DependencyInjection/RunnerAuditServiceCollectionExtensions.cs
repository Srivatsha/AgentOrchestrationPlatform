// File: RunnerAuditServiceCollectionExtensions.cs
// Registers the Runner's pieces of the shared platform audit (build-connector-credentials part 1b): its event type and the secret-delivery audit helper.
// The Worker's Program.cs calls AddPlatformAuditing (shared audit component, its own database connection) first, then this.

namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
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
        services.AddSingleton<ConnectorSecretDeliveryAudit>();
        services.AddSingleton<IConnectorSecretDeliveryAudit>(sp => sp.GetRequiredService<ConnectorSecretDeliveryAudit>());
        services.AddSingleton<IProjectLinkRefusalAudit>(sp => sp.GetRequiredService<ConnectorSecretDeliveryAudit>()); // build-project-connections D8: runner.connection.link-refused
        services.AddSingleton<IConnectorFetchAudit, ConnectorFetchAudit>();

        // build-platform-audit PA-F04: the required record of a secret asset bound into a run (SqlAssetValueSource writes it before handing the value over).
        services.AddSingleton<IAuditEventTypeProvider, AssetSecretBindingAuditEventTypes>();
        services.AddSingleton<IAssetSecretBindingAudit, AssetSecretBindingAudit>();

        // build-connection-wizard part B: the relational login delivery event and the engine's own usage events go to the platform audit (the structured-log recorder stays as a forward target).
        services.AddSingleton<IAuditEventTypeProvider, RelationalRunnerAuditEventTypes>();
        services.TryAddSingleton<AgentPlatform.RelationalEngine.Infrastructure.Usage.LoggingRelationalUsageRecorder>();
        services.AddSingleton(sp => new RelationalRunnerAudit(
            sp.GetRequiredService<AgentPlatform.Audit.Application.IAuditWriter>(),
            sp.GetRequiredService<AgentPlatform.Audit.Application.AuditCallerContextBuilder>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ServiceAuthOptions>>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RelationalRunnerAudit>>(),
            sp.GetRequiredService<AgentPlatform.RelationalEngine.Infrastructure.Usage.LoggingRelationalUsageRecorder>()));
        services.AddSingleton<IDatabaseLoginDeliveryAudit>(sp => sp.GetRequiredService<RelationalRunnerAudit>());
        services.RemoveAll<AgentPlatform.RelationalEngine.Application.Usage.IRelationalUsageRecorder>();
        services.AddSingleton<AgentPlatform.RelationalEngine.Application.Usage.IRelationalUsageRecorder>(sp => sp.GetRequiredService<RelationalRunnerAudit>());

        // build-tabular-file-reading (TF-C19): the table read audit; Granted is required, so the real writer replaces the fail-closed default.
        services.AddSingleton<IAuditEventTypeProvider, TableReadAuditEventTypes>();
        services.RemoveAll<ITableReadAudit>();
        services.AddSingleton<ITableReadAudit, TableReadAudit>();

        // build-send-email-step: the email.sent audit; the Granted record is required (written before the connection is opened), so the real writer replaces the fail-closed default.
        // (the email.sent definition is registered with the email intake audit types, which every host that sends or writes it composes)
        services.RemoveAll<IEmailSendAudit>();
        services.AddSingleton<IEmailSendAudit, EmailSendAudit>();

        // build-browser-engine: the Browser engine's audit events (BE-C56). Registered in a way that holds whichever of this call and AddBrowserEngine comes first: the engine's
        // own logging fallback is TryAdd, and any earlier registration of the seam is removed here.
        services.AddSingleton<IAuditEventTypeProvider, BrowserAuditEventTypes>();
        services.RemoveAll<AgentPlatform.BrowserEngine.Application.Sessions.IBrowserSessionAudit>();
        services.AddSingleton<AgentPlatform.BrowserEngine.Application.Sessions.IBrowserSessionAudit, RunnerBrowserAudit>();
        // build-agents-as-tools (17.1b-1): the agent.delegated audit (granted and refused delegated calls), replacing the quiet default.
        services.AddSingleton<IAuditEventTypeProvider, AgentDelegationAuditEventTypes>();
        services.RemoveAll<IAgentDelegationAudit>();
        services.AddSingleton<IAgentDelegationAudit, AgentDelegationAudit>();
        return services;
    }
}
