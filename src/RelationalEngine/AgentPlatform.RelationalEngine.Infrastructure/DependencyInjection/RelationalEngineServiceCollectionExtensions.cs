// File: RelationalEngineServiceCollectionExtensions.cs
// Composition of the Relational data engine (build-data-engine-relational), kept in its own extension method so each host composition file carries a
// SINGLE line for it (AddRelationalEngine). It registers:
//   * the options (configuration section "RelationalEngine"; every value can only LOWER a platform maximum; the retired server and port lists are ignored and logged once);
//   * the host environment (from IHostEnvironment, else the safe value Production; SE-D04: never a configuration key) and the target policy built
//     from the options plus the platform's own database endpoints taken from the ConnectionStrings section (refused always, R30; no allow-list);
//   * the platform fingerprint source (S1: the real SqlPlatformFingerprintSource over every ConnectionStrings:* value, fail closed when unreadable) handed to the provider;
//   * the SqlServer provider adapter (the only place the adapter project is named; the driver itself is referenced only by that project);
//   * the fail-closed read-only validator, the not-configured details reader and the Development integrated-security login source, each with TryAdd so
//     the real validator, the SQL details reader (Data Dev) and the Broker login source replace them; EXACTLY ONE login source is resolved per host and a failure
//     never falls through to another (R35). The Runner composes BrokerDatabaseLoginSource BEFORE this call in every environment except Development with the
//     AllowIntegratedSecurity opt-in (W34); this method's TryAdd of the integrated source is therefore only what a Development opt-in host ends up with;
//   * the resolver, concurrency limiter, usage recorder, test and discovery services, the wizard descriptor and registry, and RelationalToolRuntime;
//   * a startup check that stops the host when integrated security is enabled outside Development (R35);
//   * a decorator over IConnectorRegistry that REPORTS the connector type "Relational" so the catalog writes its rows as Available only for a Runner that
//     composes this extension (the same pattern as AddDocumentReading).

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Application.Wizard;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Catalog;
using AgentPlatform.RelationalEngine.Infrastructure.Login;
using AgentPlatform.RelationalEngine.Infrastructure.Runtime;
using AgentPlatform.RelationalEngine.Infrastructure.Usage;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection;

/// <summary>Registers the Relational engine in the Runner.</summary>
public static class RelationalEngineServiceCollectionExtensions
{
    /// <summary>Registers the engine, its seams, its runtime and the connector-registry decoration for Relational.</summary>
    /// <param name="services">The service collection; an IConnectorRegistry registration (AddAgentToolkit) must already exist.</param>
    /// <param name="configuration">The host configuration (section "RelationalEngine", and ConnectionStrings for the platform's own endpoints).</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind RelationalEngineOptions; resolve the environment; build the target policy with the platform's own endpoints.
    /// 2. Register the SqlServer adapter and the replaceable defaults (validator, details reader, login source, usage recorder).
    /// 3. Register the resolver, limiter, services, descriptor, registry, runtime and the startup check.
    /// 4. Replace the IConnectorRegistry registration with a decorator over the original that also reports "Relational".
    /// </remarks>
    public static IServiceCollection AddRelationalEngine(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RelationalEngineOptions>(configuration.GetSection(RelationalEngineOptions.SectionName));
        services.TryAddSingleton(sp => new RelationalEnvironment(sp.GetService<IHostEnvironment>()?.EnvironmentName ?? "Production"));
        services.TryAddSingleton(sp =>
        {
            var configured = sp.GetRequiredService<IOptions<RelationalEngineOptions>>().Value;
            var withPlatformEndpoints = new RelationalEngineOptions
            {
                PlatformEndpoints = configured.PlatformEndpoints.Concat(PlatformEndpointParser.FromConnectionStrings(configuration)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                QueryCostLimit = configured.QueryCostLimit,
            };
            var logger = sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("RelationalEngine");
            foreach (var key in RelationalEngineOptions.RetiredKeys.Where(k => configuration.GetSection(k).Exists()))
            {
                logger?.LogWarning("Configuration key {Key} is no longer used: outbound reach is limited by the approved connection's destination and the fixed protections, not by a list.", key);
            }

            return new DatabaseTargetPolicy(withPlatformEndpoints, sp.GetRequiredService<RelationalEnvironment>().Name);
        });

        services.TryAddSingleton<IPlatformFingerprintSource>(sp => new SqlPlatformFingerprintSource(
            configuration.GetSection("ConnectionStrings").GetChildren().Select(c => c.Value ?? string.Empty),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlPlatformFingerprintSource>>()));
        services.AddSingleton<IRelationalProvider>(sp => new SqlServerRelationalProvider(
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqlServerRelationalProvider>>(), new SystemHostAddressResolver(), sp.GetRequiredService<IPlatformFingerprintSource>()));
        services.AddSingleton<IRelationalProviderRegistry, RelationalProviderRegistry>();
        services.TryAddSingleton<IReadOnlyStatementValidator, AllowListStatementValidator>();
        // The SQL details reader and job result store need the platform database; without a connection string (a host that composes the engine for tests) the
        // not-configured reader answers every connection with the same not-found (R27).
        var platformConnectionString = configuration.GetConnectionString("AgentRunner");
        if (string.IsNullOrWhiteSpace(platformConnectionString))
        {
            services.TryAddSingleton<IRelationalConnectionDetailsReader, NotConfiguredConnectionDetailsReader>();
            services.TryAddSingleton<IRelationalLoginTargetReader, NotConfiguredLoginTargetReader>();
        }
        else
        {
            services.TryAddSingleton<IRelationalConnectionDetailsReader>(_ => new SqlRelationalConnectionDetailsReader(platformConnectionString));
            services.TryAddSingleton<IRelationalLoginTargetReader>(_ => new SqlRelationalLoginTargetReader(platformConnectionString)); // WB-F01(a): the login source own read for its host decision.
            services.TryAddSingleton<IRelationalJobResultStore>(_ => new SqlRelationalJobResultStore(platformConnectionString));
            services.TryAddSingleton<ILinkLoginCheckTargetReader>(_ => new SqlLinkLoginCheckTargetReader(platformConnectionString)); // build-project-connections-b L2: the link revision's frozen pair for a claimed link login check.
        }

        services.TryAddSingleton<IDatabaseLoginSource, IntegratedSecurityLoginSource>();
        services.TryAddSingleton<IRelationalUsageRecorder, LoggingRelationalUsageRecorder>();

        services.AddSingleton<RelationalConnectionResolver>();
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<RelationalEngineOptions>>().Value;
            return new ConnectionConcurrencyLimiter(options.EffectiveConcurrency(), TimeSpan.FromSeconds(RelationalLimits.ConcurrencyWaitSeconds));
        });
        services.AddSingleton<IRelationalConnectionTestService, RelationalConnectionTestService>();
        services.AddSingleton<IRelationalDiscoveryService, RelationalDiscoveryService>();
        services.AddSingleton<IRelationalQueryTestService, RelationalQueryTestService>();
        services.AddSingleton<IRelationalLinkLoginCheckService, RelationalLinkLoginCheckService>();
        services.AddSingleton<IConnectionEngineDescriptor, SqlServerConnectionEngineDescriptor>();
        services.AddSingleton<IConnectionEngineDescriptorRegistry, ConnectionEngineDescriptorRegistry>();
        services.AddSingleton<IRelationalToolRuntime, RelationalToolRuntime>();
        services.AddHostedService<RelationalEngineStartupCheck>();

        var original = services.LastOrDefault(d => d.ServiceType == typeof(IConnectorRegistry))
            ?? throw new InvalidOperationException("AddRelationalEngine must be called after AddAgentToolkit (no IConnectorRegistry is registered).");
        if (original.ImplementationFactory is null)
        {
            throw new InvalidOperationException("The IConnectorRegistry registration must be a factory registration to be decorated.");
        }

        services.Remove(original);
        services.AddSingleton<IConnectorRegistry>(sp => new RelationalAwareConnectorRegistry((IConnectorRegistry)original.ImplementationFactory(sp)));
        return services;
    }
}
