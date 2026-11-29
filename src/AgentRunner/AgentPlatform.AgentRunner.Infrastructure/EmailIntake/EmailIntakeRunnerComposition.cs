// File: EmailIntakeRunnerComposition.cs
// The Runner's email intake composition (build-email-intake; threat model 5.1): the execution zone is the ONLY place that composes mail egress. It adds to the
// mail-library-free core (AddEmailIntakeRunnerCore) the operator and address policy over the shared private/reserved classifier (CC-27), the IMAP factory and the MIME
// parser from the MailKit adapter, the Graph factory (serves only when EmailIntake:Graph:Enabled; never tested against a real tenant, Q7), and the Broker-backed
// mailbox credential source. The hosted services are added by AddAgentRunnerWorkerHost; EmailIntake:Enabled gates them.
// It also reports the Mailbox engine to the connector catalog (MailboxConnectorCatalog): imap Available with EmailIntake:Enabled, graph only with Graph enabled too.

namespace AgentPlatform.AgentRunner.Infrastructure.EmailIntake;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Infrastructure;
using AgentPlatform.EmailIntake.MailKit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>Composes email intake in the Runner.</summary>
public static class EmailIntakeRunnerComposition
{
    /// <summary>Decorates the connector registry and the connector definition source with the Mailbox engine report.</summary>
    /// <param name="services">The services (AddAgentToolkit must have registered both).</param>
    /// <remarks>
    /// Steps:
    /// 1. Replace the last IConnectorRegistry registration (a factory) with MailboxAwareConnectorRegistry over it.
    /// 2. Replace the last IConnectorDefinitionSource registration (type, factory or instance) with MailboxConnectorDefinitionSource over it, reading EmailIntakeOptions.
    /// </remarks>
    private static void AddMailboxCatalogReport(IServiceCollection services)
    {
        var registry = services.LastOrDefault(d => d.ServiceType == typeof(IConnectorRegistry))
            ?? throw new InvalidOperationException("AddEmailIntakeRunner must be called after AddAgentToolkit (no IConnectorRegistry is registered).");
        if (registry.ImplementationFactory is null)
        {
            throw new InvalidOperationException("The IConnectorRegistry registration must be a factory registration to be decorated.");
        }

        services.Remove(registry);
        services.AddSingleton<IConnectorRegistry>(sp => new MailboxAwareConnectorRegistry((IConnectorRegistry)registry.ImplementationFactory(sp)));

        var source = services.LastOrDefault(d => d.ServiceType == typeof(IConnectorDefinitionSource))
            ?? throw new InvalidOperationException("AddEmailIntakeRunner must be called after AddAgentToolkit (no IConnectorDefinitionSource is registered).");
        services.Remove(source);
        services.AddSingleton<IConnectorDefinitionSource>(sp =>
        {
            var inner = source.ImplementationInstance as IConnectorDefinitionSource
                ?? (source.ImplementationFactory is not null
                    ? (IConnectorDefinitionSource)source.ImplementationFactory(sp)
                    : (IConnectorDefinitionSource)ActivatorUtilities.CreateInstance(sp, source.ImplementationType!));
            return new MailboxConnectorDefinitionSource(inner, sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value);
        });
    }

    /// <summary>Adds email intake to the Runner.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The environment name.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <returns>The services.</returns>
    /// <remarks>
    /// Steps: the core; the target policy (the fixed protections; the retired server and port lists are logged once); the IMAP and Graph factories; the parser;
    /// the credential source over the Broker client (which must support probe leases); finally decorate the connector registry and the definition source so the startup
    /// catalog registration reports the Mailbox engine (needs AddAgentToolkit first).
    /// </remarks>
    public static IServiceCollection AddEmailIntakeRunner(this IServiceCollection services, IConfiguration configuration, string environmentName, string connectionString)
    {
        services.AddEmailIntakeRunnerCore(configuration, environmentName, connectionString, configuration["ServiceAuth:ClientId"] ?? "agent-runner");
        services.TryAddSingleton(sp =>
        {
            foreach (var key in EmailIntakeOptions.RetiredKeys.Where(k => configuration.GetSection(k).Exists()))
            {
                sp.GetService<ILoggerFactory>()?.CreateLogger("EmailIntake").LogWarning("Configuration key {Key} is no longer used: outbound reach is limited by the approved connection's destination and the fixed protections, not by a list.", key);
            }

            // SE-D04: the environment comes from the registered IHostEnvironment only (else Production); SE-D08: the host's shared platform endpoint set.
            return new MailboxTargetPolicy(
                sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value,
                sp.GetService<Microsoft.Extensions.Hosting.IHostEnvironment>()?.EnvironmentName ?? "Production",
                sp.GetService<AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet>() ?? AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.FromSettings(configuration.AsEnumerable()));
        });
        services.AddSingleton<IMailboxClientFactory>(sp => new ImapMailboxClientFactory(sp.GetRequiredService<MailboxTargetPolicy>()));
        services.AddSingleton<IMailboxClientFactory>(sp => new GraphMailboxClientFactory(sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value, sp.GetRequiredService<MailboxTargetPolicy>()));
        services.TryAddSingleton<IMailParser>(_ => new MimeKitMailParser());
        services.TryAddScoped<IIntakeCredentialSource>(sp => new MailboxCredentialSource(
            sp.GetRequiredService<ICredentialBrokerClient>() as IProbeCredentialBrokerClient ?? throw new InvalidOperationException("The Broker client does not support probe leases."),
            sp.GetRequiredService<ICredentialHostPolicy>(),
            sp.GetRequiredService<IIntakeAudit>(),
            sp.GetRequiredService<ILogger<MailboxCredentialSource>>()));
        // build-send-email-step: "Send a test email to me" jobs run through the same SMTP sender, compose rules and audit as the workflow step.
        services.TryAddScoped<IMailboxSendTestRunner>(sp => new MailboxSendTestRunner(
            sp.GetRequiredService<IIntakeCredentialSource>(),
            sp.GetRequiredService<IMailSender>(),
            sp.GetRequiredService<AgentPlatform.AgentRunner.Application.Interfaces.IEmailSendAudit>(),
            sp.GetRequiredService<ILogger<MailboxSendTestRunner>>()));
        AddMailboxCatalogReport(services);
        return services;
    }
}
