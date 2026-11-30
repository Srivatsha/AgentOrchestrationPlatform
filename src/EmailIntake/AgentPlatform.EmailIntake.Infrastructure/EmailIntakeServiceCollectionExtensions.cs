// File: EmailIntakeServiceCollectionExtensions.cs
// The compositions of email intake that hold NO mail library and NO mail egress (EI-C03): this assembly is loaded by the Platform API, so it never references the MailKit
// adapter or the Graph client. AddEmailIntakeRunnerCore (called by the Runner's own composition, which adds the IMAP and Graph factories, the MIME parser and the Broker
// credential source): options and their start-time validator (EI-C08), the SQL stores and rate limiter, the attachment writer, the audit writer and event types, the
// cycle and job services and the worker. AddEmailIntakePlatformApi (Platform API): the intake route service, the dispatcher, its stores and its hosted service.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.EmailIntake.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Email intake compositions.</summary>
public static class EmailIntakeServiceCollectionExtensions
{
    /// <summary>Composes the mail-library-free half of the Runner side; the Runner adds IMailboxClientFactory, IMailParser and IIntakeCredentialSource.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration (section EmailIntake).</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <param name="clientId">The Runner's registered service client id (audit caller).</param>
    /// <returns>The services.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind and validate options at start (a Development-only setting in another environment stops the host).
    /// 2. Register the stores, limiter, writer and audit; the cycle and job services are scoped (one per cycle or job); the worker is a singleton.
    /// </remarks>
    public static IServiceCollection AddEmailIntakeRunnerCore(this IServiceCollection services, IConfiguration configuration, string environmentName, string connectionString, string clientId)
    {
        AddOptions(services, configuration, environmentName);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IIntakeRunnerStore>(_ => new SqlIntakeRunnerStore(() => connectionString));
        services.TryAddSingleton<IIntakeMessageStore>(_ => new SqlIntakeMessageStore(() => connectionString));
        services.TryAddSingleton<IIntakeRateLimiter>(sp => new SqlIntakeRateLimiter(() => connectionString, sp.GetRequiredService<IOptions<EmailIntakeOptions>>().Value, sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IMailboxJobStore>(_ => new SqlMailboxJobStore(() => connectionString));
        services.TryAddScoped<IIntakeArtifactWriter, IntakeArtifactWriter>();
        AddArtifactAccess(services, _ => connectionString);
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
            sp.GetRequiredService<ILogger<MailboxJobService>>(),
            sp.GetService<IMailboxSendTestRunner>()));
        services.TryAddSingleton<EmailIntakeWorker>();
        services.TryAddSingleton(_ => new IntakeArtifactHousekeeping(() => connectionString)); // EI-R09: run hourly by EmailIntakeHostedService
        return services;
    }

    /// <summary>Composes the Platform API side of email intake: the route service, the dispatcher, their stores and the dispatcher's hosted service.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The environment name.</param>
    /// <param name="connectionString">Resolves the platform connection string at use time (after any vault overlay).</param>
    /// <returns>The services.</returns>
    /// <remarks>
    /// Steps: options and validator; the stores; the route service (scoped: it needs the request's IIntakeCallerContext, which the host registers); the dispatcher
    /// service (scoped: it needs the host's IIntakeRunStarter and IIntakeServicePermission); audit with the email-intake client id. The host adds IntakeDispatcherHostedService itself
    /// when its background services are enabled.
    /// No mailbox adapter, MailKit, Graph client or Broker client is composed here (EI-C03).
    /// </remarks>
    public static IServiceCollection AddEmailIntakePlatformApi(this IServiceCollection services, IConfiguration configuration, string environmentName, Func<IServiceProvider, string> connectionString)
    {
        AddOptions(services, configuration, environmentName);
        services.TryAddSingleton<IIntakeApiStore>(sp => new SqlIntakeApiStore(() => connectionString(sp)));
        services.TryAddSingleton<IIntakeDispatchStore>(sp => new SqlIntakeDispatchStore(() => connectionString(sp)));
        services.TryAddSingleton(sp => new IntakeHousekeeping(() => connectionString(sp)));
        AddAudit(services, "email-intake");
        AddArtifactAccess(services, connectionString);
        services.TryAddScoped<IntakeService>();
        services.TryAddScoped<IntakeDispatcherService>();
        return services;
    }

    /// <summary>Binds the options and registers the start-time validator.</summary>
    /// <param name="services">The services.</param>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environmentName">The environment name.</param>
    internal static void AddOptions(IServiceCollection services, IConfiguration configuration, string environmentName)
    {
        services.AddOptions<EmailIntakeOptions>().Bind(configuration.GetSection(EmailIntakeOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EmailIntakeOptions>>(new EmailIntakeOptionsValidator(environmentName)));
    }

    /// <summary>Registers the intake artifact read policy and grant store (Q1).</summary>
    /// <param name="services">The services.</param>
    /// <param name="connectionString">Resolves the connection string.</param>
    internal static void AddArtifactAccess(IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.TryAddSingleton(sp => new SqlIntakeArtifactAccess(() => connectionString(sp)));
        services.TryAddSingleton<IIntakeArtifactReadPolicy>(sp => sp.GetRequiredService<SqlIntakeArtifactAccess>());
        services.TryAddSingleton<IMessageArtifactGrantStore>(sp => sp.GetRequiredService<SqlIntakeArtifactAccess>());
        services.TryAddSingleton<IQueueItemMessageLookup>(sp => sp.GetRequiredService<SqlIntakeArtifactAccess>());
    }

    /// <summary>Registers the audit writer and the event types.</summary>
    /// <param name="services">The services.</param>
    /// <param name="clientId">The host's service client id.</param>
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
