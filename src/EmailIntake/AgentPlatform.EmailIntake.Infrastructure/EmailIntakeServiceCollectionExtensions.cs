// File: EmailIntakeServiceCollectionExtensions.cs
// The compositions of email intake. AddEmailIntakeRunner (Runner Worker, through AgentRunner.Infrastructure): options and their start-time validator (EI-C08), the
// operator and address policy over the shared classifier, the IMAP factory (MailKit adapter) and, only when EmailIntake:Graph:Enabled, the Graph factory (Q7),
// the MIME parser, the SQL stores and rate limiter, the attachment writer, the audit writer and event types, the cycle service, the worker and its hosted
// service. The host registers IIntakeCredentialSource itself (the Broker client lives in the Runner). AddEmailIntakePlatformApi (Platform API) composes the
// intake route service, the dispatcher and its stores only: no adapter, no MailKit, no Broker client (EI-C03, threat model 5.1).

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.MailKit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Email intake compositions.</summary>
public static class EmailIntakeServiceCollectionExtensions
{
    /// <summary>Composes the Runner side of email intake.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration (section EmailIntake).</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <param name="clientId">The Runner's registered service client id (audit caller).</param>
    /// <param name="registerHostedServices">False to compose everything but the two hosted services (the Runner registers them in its worker host).</param>
    /// <returns>The services.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind and validate options at start (a Development-only setting in another environment stops the host).
    /// 2. Register the policy, factories, parser, stores, limiter, writers and audit; the cycle service is scoped (one per cycle).
    /// 3. Register the worker and its hosted service.
    /// </remarks>
    public static IServiceCollection AddEmailIntakeRunner(this IServiceCollection services, IConfiguration configuration, string environmentName, string connectionString, string clientId, bool registerHostedServices = true)
    {
        AddOptions(services, configuration, environmentName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new MailboxTargetPolicy(
            sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value,
            environmentName,
            address => sp.GetService<INetworkAddressClassifier>()?.IsPrivateOrReserved(address) ?? true));
        services.AddSingleton<IMailboxClientFactory>(sp => new ImapMailboxClientFactory(sp.GetRequiredService<MailboxTargetPolicy>()));
        services.AddSingleton<IMailboxClientFactory>(sp => new GraphMailboxClientFactory(sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value, sp.GetRequiredService<MailboxTargetPolicy>()));
        services.TryAddSingleton<IMailParser>(_ => new MimeKitMailParser());
        services.TryAddSingleton<IIntakeRunnerStore>(_ => new SqlIntakeRunnerStore(() => connectionString));
        services.TryAddSingleton<IIntakeMessageStore>(_ => new SqlIntakeMessageStore(() => connectionString));
        services.TryAddSingleton<IIntakeRateLimiter>(sp => new SqlIntakeRateLimiter(() => connectionString, sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IMailboxJobStore>(_ => new SqlMailboxJobStore(() => connectionString));
        services.TryAddScoped<IIntakeArtifactWriter, IntakeArtifactWriter>();
        AddAudit(services, clientId);
        services.TryAddScoped(sp => new EmailIntakeCycleService(
            sp.GetRequiredService<IIntakeRunnerStore>(),
            sp.GetRequiredService<IIntakeMessageStore>(),
            sp.GetRequiredService<IIntakeCredentialSource>(),
            sp.GetServices<IMailboxClientFactory>(),
            sp.GetRequiredService<IMailParser>(),
            sp.GetRequiredService<IIntakeArtifactWriter>(),
            sp.GetRequiredService<IIntakeRateLimiter>(),
            sp.GetRequiredService<IIntakeAudit>(),
            sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value,
            sp.GetRequiredService<ILogger<EmailIntakeCycleService>>()));
        services.TryAddScoped(sp => new MailboxJobService(
            sp.GetRequiredService<IMailboxJobStore>(),
            sp.GetRequiredService<IIntakeCredentialSource>(),
            sp.GetServices<IMailboxClientFactory>(),
            sp.GetRequiredService<ILogger<MailboxJobService>>()));
        services.TryAddSingleton<EmailIntakeWorker>();
        if (registerHostedServices)
        {
            services.AddHostedService<EmailIntakeHostedService>();
            services.AddHostedService<MailboxJobHostedService>();
        }
        return services;
    }

    /// <summary>Binds the options and registers the start-time validator.</summary>
    internal static void AddOptions(IServiceCollection services, IConfiguration configuration, string environmentName)
    {
        services.AddOptions<EmailIntakeOptions>().Bind(configuration.GetSection(EmailIntakeOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EmailIntakeOptions>>(new EmailIntakeOptionsValidator(environmentName)));
    }

    /// <summary>Registers the audit writer and the event types.</summary>
    internal static void AddAudit(IServiceCollection services, string clientId)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuditEventTypeProvider, IntakeAuditEventTypes>());
        services.TryAddSingleton<IIntakeAudit>(sp => new IntakeAuditWriter(
            sp.GetRequiredService<IAuditWriter>(),
            sp.GetRequiredService<AuditCallerContextBuilder>(),
            clientId,
            sp.GetRequiredService<ILogger<IntakeAuditWriter>>(),
            sp.GetService<IAuditCoalescingWriter>()));
    }
}
