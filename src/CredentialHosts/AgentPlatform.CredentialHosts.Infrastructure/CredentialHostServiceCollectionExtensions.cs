// File: CredentialHostServiceCollectionExtensions.cs
// The composition surface of the CredentialHosts component. ONLY a host's Program.cs calls this (the project graph keeps every other project off this Infrastructure):
//   * AddPlatformEndpointAddressRefresh  the host's shared PlatformEndpointSet and its address refresher (SE-D05), composed by the Agent Runner.
//   * AddCredentialHostPolicy            the decision service (ICredentialHostPolicy, ICredentialScopeBindingReader) over the SQL revision reader. Composed by the Credential
//                                        Broker, the Agent Runner and the Platform API, each with its OWN platform connection string.
// There is no list management any more (owner decision 2026-11-20). The connection string is resolved lazily through a delegate: a host applies its vault overlay after services are
// registered, so the string must be read at use time.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Registers the CredentialHosts services.</summary>
public static class CredentialHostServiceCollectionExtensions
{
    /// <summary>Registers the destination decision service and its SQL revision reader.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolves the host's platform connection string when first needed (after any vault overlay).</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>Steps: register the reader (singleton, stateless); register the policy once and expose it as both ICredentialHostPolicy and ICredentialScopeBindingReader.</remarks>
    public static IServiceCollection AddCredentialHostPolicy(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.TryAddSingleton<IRevisionBindingReader>(sp => new SqlRevisionBindingReader(
            () => connectionString(sp), sp.GetRequiredService<ILogger<SqlRevisionBindingReader>>()));
        services.TryAddSingleton<ICredentialScopeCatalog>(sp => new SqlCredentialScopeCatalog(() => connectionString(sp)));
        services.TryAddSingleton<CredentialHostPolicy>();
        services.TryAddSingleton<ICredentialHostPolicy>(sp => sp.GetRequiredService<CredentialHostPolicy>());
        services.TryAddSingleton<ICredentialScopeBindingReader>(sp => sp.GetRequiredService<CredentialHostPolicy>());
        return services;
    }

    /// <summary>
    /// SE-D05: registers the host's ONE shared <see cref="PlatformEndpointSet"/> (derived from the host's own configuration, when no component registered it first) and the hosted refresher
    /// that resolves its names (and the host's interface addresses for wildcard listen ports) at start-up and periodically, so every egress policy refuses the platform by resolved address.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="settings">The host's flattened configuration (<c>IConfiguration.AsEnumerable()</c>).</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>Steps: TryAdd the set from the settings (the same factory the Toolkit and the browser engine use, so whichever registers first is the one shared instance); add the refresher once.</remarks>
    public static IServiceCollection AddPlatformEndpointAddressRefresh(this IServiceCollection services, IEnumerable<KeyValuePair<string, string?>> settings)
    {
        services.TryAddSingleton(_ => PlatformEndpointSet.FromSettings(settings));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, PlatformEndpointAddressRefresher>());
        return services;
    }

    /// <summary>
    /// Registers the "logins by name" service and its SQL stores (build-browser-connection-wizard A3/A4). The Platform API host adds the adapters this service needs
    /// (the entry namer, the audit, the project reach and the Credential asset creator) in its own composition. Revision 3: there is no vault writer any more.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolves the host's platform connection string when first needed (after any vault overlay).</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>Steps: register the tenant scope registry, the Credential asset reader and the SE-L01 "login replaced" marker reader (singletons, stateless), the in-memory rate limiter (one per process) and the scoped service.</remarks>
    public static IServiceCollection AddCredentialLogins(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.TryAddSingleton<ICredentialLoginScopes>(sp => new SqlCredentialLoginScopes(() => connectionString(sp)));
        services.TryAddSingleton<ICredentialLoginAssetReader>(sp => new SqlCredentialLoginAssetReader(() => connectionString(sp)));
        services.TryAddSingleton<ICredentialLoginMarkerReader>(sp => new SqlCredentialLoginMarkerReader(() => connectionString(sp)));
        services.TryAddSingleton<ICredentialLoginUsageReader>(sp => new SqlCredentialLoginUsageReader(() => connectionString(sp)));
        services.TryAddSingleton<ICredentialLoginRateLimiter>(sp => new SlidingWindowLoginRateLimiter(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddSingleton<ICredentialPresenceChecks>(sp => new SqlCredentialPresenceChecks(() => connectionString(sp))); // R3-B3: the Platform API only queues and reads rows; the Broker answers them
        services.TryAddSingleton<IVaultCheckRateLimiter>(sp => new SlidingWindowVaultCheckRateLimiter(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.TryAddScoped<CredentialLoginService>();
        return services;
    }

    /// <summary>Registers the destination decision service with a fixed connection string.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <returns><paramref name="services"/>.</returns>
    public static IServiceCollection AddCredentialHostPolicy(this IServiceCollection services, string connectionString) =>
        services.AddCredentialHostPolicy(_ => connectionString);
}
