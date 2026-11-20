// File: EmailIntakeRunnerComposition.cs
// The Runner's email intake composition (build-email-intake; threat model 5.1): the execution zone is the ONLY place that composes mail egress. It adds to the
// mail-library-free core (AddEmailIntakeRunnerCore) the operator and address policy over the shared private/reserved classifier (CC-27), the IMAP factory and the MIME
// parser from the MailKit adapter, the Graph factory (serves only when EmailIntake:Graph:Enabled; never tested against a real tenant, Q7), and the Broker-backed
// mailbox credential source. The hosted services are added by AddAgentRunnerWorkerHost; EmailIntake:Enabled gates them.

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
    /// <summary>Adds email intake to the Runner.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The environment name.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <returns>The services.</returns>
    /// <remarks>
    /// Steps: the core; the target policy (fail closed: without a classifier every non-loopback address counts as private); the IMAP and Graph factories; the parser;
    /// the credential source over the Broker client (which must support probe leases).
    /// </remarks>
    public static IServiceCollection AddEmailIntakeRunner(this IServiceCollection services, IConfiguration configuration, string environmentName, string connectionString)
    {
        services.AddEmailIntakeRunnerCore(configuration, environmentName, connectionString, configuration["ServiceAuth:ClientId"] ?? "agent-runner");
        services.TryAddSingleton(sp => new MailboxTargetPolicy(
            sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value,
            environmentName,
            address => sp.GetService<INetworkAddressClassifier>()?.IsPrivateOrReserved(address) ?? true));
        services.AddSingleton<IMailboxClientFactory>(sp => new ImapMailboxClientFactory(sp.GetRequiredService<MailboxTargetPolicy>()));
        services.AddSingleton<IMailboxClientFactory>(sp => new GraphMailboxClientFactory(sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value, sp.GetRequiredService<MailboxTargetPolicy>()));
        services.TryAddSingleton<IMailParser>(_ => new MimeKitMailParser());
        services.TryAddScoped<IIntakeCredentialSource>(sp => new MailboxCredentialSource(
            sp.GetRequiredService<ICredentialBrokerClient>() as IProbeCredentialBrokerClient ?? throw new InvalidOperationException("The Broker client does not support probe leases."),
            sp.GetRequiredService<ICredentialHostPolicy>(),
            sp.GetRequiredService<IIntakeAudit>(),
            sp.GetRequiredService<ILogger<MailboxCredentialSource>>()));
        return services;
    }
}
