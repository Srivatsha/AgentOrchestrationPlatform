// File: BrowserEngineServiceCollectionExtensions.cs
// Composition of the Browser engine (build-browser-engine), kept in its own extension method so the Runner's composition file carries a SINGLE line for it
// (AddBrowserEngine). The engine is composed in the RUNNER only (BE-C53, BE-C55): the Platform API and the Gateway never reference this project. It registers:
//   * the options (configuration section "BrowserEngine"), the environment (from IHostEnvironment, else the safe Production; SE-D04: never a configuration key) and
//     the platform's own endpoints (derived from the host configuration; there are no host or port lists since owner decision 2026-11-20, and BrowserEngine:AllowedPorts is logged
//     once as retired). Secure text has no gate seam: it types a Credential asset only on the connection's own approved origin (fixed protection D4, in the runtime);
//   * the Playwright engine (the only place the adapter project is named), the session registry, the capacity limiter, the address classifier (a decorator over the
//     platform's INetworkAddressClassifier, BE-C07), the host resolver, the session service and the tool runtime;
//   * the registration check (BE-C27, BE-C46) and a decorator over IConnectorRegistry that REPORTS the connector type "BrowserAutomation" only when the engine is registered,
//     so the startup catalog registration marks the 24 operations Available only for a Runner that can really run them (the same pattern as AddRelationalEngine);
//   * the reaper hosted service (purge at start, idle and lifetime expiry, close at shutdown) and the lifecycle seam the run-end activity calls.
// TryAdd is used for the seams a test or part 2 replaces (host resolver, evidence store, session audit).

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Catalog;
using AgentPlatform.BrowserEngine.Infrastructure.Network;
using AgentPlatform.BrowserEngine.Infrastructure.Runtime;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using AgentPlatform.BrowserEngine.Playwright;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;

/// <summary>Registers the Browser engine in the Runner.</summary>
public static class BrowserEngineServiceCollectionExtensions
{
    /// <summary>Registers the engine, its seams, its runtime and the connector-registry decoration for BrowserAutomation.</summary>
    /// <param name="services">The service collection; AddAgentToolkit must already have registered IConnectorRegistry and INetworkAddressClassifier.</param>
    /// <param name="configuration">The host configuration (sections "BrowserEngine" and "AgentToolkit").</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind the options (logging once any retired list key), resolve the environment and derive the platform's own endpoints.
    /// 2. Register the engine, registry, limiter, classifier, resolver, session service, runtime and the registration check.
    /// 3. Register the reaper and the lifecycle seam.
    /// 4. Replace the IConnectorRegistry registration with a decorator that also reports "BrowserAutomation" when the engine is registered.
    /// </remarks>
    public static IServiceCollection AddBrowserEngine(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<BrowserEngineOptions>(configuration.GetSection(BrowserEngineOptions.SectionName));
        services.AddSingleton(sp =>
        {
            // Owner decision 2026-11-20: BrowserEngine:AllowedPorts (and any outbound host list) is retired; log once when a host still carries it, and never read it.
            var logger = sp.GetService<ILoggerFactory>()?.CreateLogger("BrowserEngine");
            foreach (var key in BrowserEngineOptions.RetiredKeys.Where(k => configuration.GetSection(k).Exists()))
            {
                logger?.LogWarning("Configuration key {Key} is no longer used: browser navigation keeps only the fixed protections, and network egress is the enterprise network's job.", key);
            }

            return sp.GetRequiredService<IOptions<BrowserEngineOptions>>().Value;
        });
        services.TryAddSingleton(sp => new BrowserEnvironment(sp.GetService<IHostEnvironment>()?.EnvironmentName ?? "Production"));
        // Owner decision 2026-11-20: no host lists; the platform's own endpoints come from the host's configuration (the Runner registers the same set for the HTTP engine).
        services.TryAddSingleton(_ => AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.FromSettings(configuration.AsEnumerable()));

        // The Browser engine is optional per Runner (off by default): its manifest is skipped quietly, not failed, by the startup catalog registration of a Runner that does not run it.
        services.AddSingleton(new OptionalConnectorType(BrowserConstants.ConnectorType));

        services.AddSingleton<PlaywrightBrowserEngine>();
        services.AddSingleton<IBrowserEngine>(sp => sp.GetRequiredService<PlaywrightBrowserEngine>());
        services.AddSingleton<BrowserSessionRegistry>();
        services.AddSingleton<BrowserCapacityLimiter>();
        services.AddSingleton(sp =>
        {
            var shared = sp.GetRequiredService<INetworkAddressClassifier>();
            return new BrowserAddressClassifier(shared.IsPrivateOrReserved);
        });
        services.TryAddSingleton<IBrowserHostResolver, SystemBrowserHostResolver>();
        services.TryAddSingleton<IBrowserSessionAudit, LoggingBrowserSessionAudit>();
        services.TryAddSingleton<IBrowserEvidenceStore, SinkBackedEvidenceStore>();
        services.TryAddSingleton<IFreeMemoryProbe, SystemFreeMemoryProbe>();
        services.AddSingleton<BrowserEngineRegistration>(sp => new BrowserEngineRegistration(
            sp.GetRequiredService<IBrowserEngine>(), sp.GetRequiredService<BrowserEngineOptions>(), name => Environment.GetEnvironmentVariable(name), sp.GetRequiredService<ILogger<BrowserEngineRegistration>>()));
        services.AddSingleton<BrowserSessionService>();
        services.AddSingleton<IBrowserRunLifecycle>(sp => sp.GetRequiredService<BrowserSessionService>());
        services.AddSingleton<IBrowserToolRuntime, BrowserToolRuntime>();
        // build-browser-connection-wizard A2: the start-page probe of the wizard's Test step (same launch path as tool sessions; BROWSER_UNAVAILABLE while the engine is not registered).
        services.AddSingleton<IBrowserStartPageProbe, BrowserStartPageProbe>();
        services.AddHostedService<BrowserSessionReaper>();

        var original = services.LastOrDefault(d => d.ServiceType == typeof(IConnectorRegistry))
            ?? throw new InvalidOperationException("AddBrowserEngine must be called after AddAgentToolkit (no IConnectorRegistry is registered).");
        if (original.ImplementationFactory is null)
        {
            throw new InvalidOperationException("The IConnectorRegistry registration must be a factory registration to be decorated.");
        }

        services.Remove(original);
        services.AddSingleton<IConnectorRegistry>(sp => new BrowserAwareConnectorRegistry((IConnectorRegistry)original.ImplementationFactory(sp), sp.GetRequiredService<BrowserEngineRegistration>()));
        return services;
    }
}
