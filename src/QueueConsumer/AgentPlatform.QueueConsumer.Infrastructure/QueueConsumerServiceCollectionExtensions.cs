// File: QueueConsumerServiceCollectionExtensions.cs
// The composition entry points of the queue consumer, called from the Platform API's Program.cs (the only file allowed to import this namespace):
//   AddQueueConsumer                    registers the cycle, the options, the tenant scope and the SQL trigger source. The host registers what only it can supply: the audit port
//                                       (over IAuditWriter), the engine recovery port (over the Gateway's observer and repair writer) and ITriggeredRunStarter (the one start seam).
//   AddQueueConsumerBackgroundServices  registers the lease-guarded hosted service unless BackgroundServices:Enabled is false.
// Options come from BackgroundServices:QueueConsumer (PollInterval, StaleClaimThreshold, RunCheckAfter, RunRecheckInterval, MaxStartsPerTriggerPerCycle, MaxOutcomesPerCycle,
// MaxEngineChecksPerCycle, MaxPayloadBytes); every default is the safe one.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using AgentPlatform.Coordination.Application;
using AgentPlatform.Coordination.Infrastructure;
using AgentPlatform.QueueConsumer.Application;

namespace AgentPlatform.QueueConsumer.Infrastructure;

/// <summary>Dependency-injection entry points for the queue consumer.</summary>
public static class QueueConsumerServiceCollectionExtensions
{
    /// <summary>Registers the queue worker's cycle and its infrastructure ports.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Reads ConnectionStrings:Gateway (the platform database) and BackgroundServices:QueueConsumer.</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind the options (defaults when the section is absent) and validate them; an invalid value stops the host at startup.
    /// 2. Register the SQL trigger source, the tenant scope runner and the (scoped) cycle. TimeProvider is registered if the host has not.
    /// </remarks>
    public static IServiceCollection AddQueueConsumer(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Gateway")
            ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required for the queue consumer.");

        var options = new QueueConsumerOptions();
        configuration.GetSection("BackgroundServices:QueueConsumer").Bind(options);
        var problems = options.Validate();
        if (problems.Count > 0)
        {
            // Fail at startup, not at the first cycle: a zero bound or a tiny stale threshold must never run.
            throw new InvalidOperationException("BackgroundServices:QueueConsumer is invalid: " + string.Join(" ", problems));
        }

        services.AddSingleton(options);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IQueueTriggerSource>(_ => new SqlQueueTriggerSource(connectionString));
        services.AddSingleton<IQueueConsumerScope, QueueConsumerScope>();
        services.AddSingleton<IQueueRunFactsReader>(_ => new SqlQueueRunFactsReader(connectionString)); // build-queue-dispatch: version and approvals of a finished run
        services.AddSingleton<IQueueItemHistoryStore>(_ => new SqlQueueItemHistoryStore(connectionString)); // build-queue-dispatch: the only writer of AttemptsData
        services.AddScoped<QueueConsumerCycle>();
        return services;
    }

    /// <summary>Registers the lease-guarded hosted service. Does nothing when <c>BackgroundServices:Enabled</c> is false.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Reads the switch, ConnectionStrings:Gateway (the lease lives there) and the lease timing keys.</param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddQueueConsumerBackgroundServices(this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.AreBackgroundServicesEnabled())
        {
            return services;
        }

        var connectionString = configuration.GetConnectionString("Gateway")
            ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required to run the queue consumer (its lease lives in that database).");

        services.AddCoordinationLeaseTiming(configuration);
        services.AddSingleton(sp => new QueueConsumerHostedService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<ILogger<QueueConsumerHostedService>>(),
            new SqlDistributedLeaseFactory(connectionString),
            sp.GetRequiredService<LeaseTimingOptions>(),
            sp.GetRequiredService<QueueConsumerOptions>()));
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<QueueConsumerHostedService>());
        return services;
    }
}
