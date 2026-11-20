// File: CredentialHostServiceCollectionExtensions.cs
// The composition surface of the CredentialHosts component. ONLY a host's Program.cs calls these (the project graph keeps every other project off this Infrastructure):
//   * AddCredentialHostPolicy            the decision service (ICredentialHostPolicy, ICredentialScopeBindingReader) over the SQL list reader. Composed by the Credential
//                                        Broker, the Agent Runner and the Platform API, each with its OWN platform connection string.
//   * AddCredentialHostListManagement    the Admin list service, store, platform network list and (the host registers ICredentialHostAudit itself, over IAuditWriter).
//                                        Platform API only.
// The connection string is resolved lazily through a delegate: a host applies its vault overlay after services are registered, so the string must be read at use time.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Registers the CredentialHosts services.</summary>
public static class CredentialHostServiceCollectionExtensions
{
    /// <summary>Registers the host decision service and its SQL list reader.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolves the host's platform connection string when first needed (after any vault overlay).</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>Steps: register the reader (singleton, stateless); register the policy once and expose it as both ICredentialHostPolicy and ICredentialScopeBindingReader.</remarks>
    public static IServiceCollection AddCredentialHostPolicy(this IServiceCollection services, Func<IServiceProvider, string> connectionString)
    {
        services.TryAddSingleton<ICredentialHostListReader>(sp => new SqlCredentialHostListReader(
            () => connectionString(sp), sp.GetRequiredService<ILogger<SqlCredentialHostListReader>>()));
        services.TryAddSingleton<CredentialHostPolicy>();
        services.TryAddSingleton<ICredentialHostPolicy>(sp => sp.GetRequiredService<CredentialHostPolicy>());
        services.TryAddSingleton<ICredentialScopeBindingReader>(sp => sp.GetRequiredService<CredentialHostPolicy>());
        return services;
    }

    /// <summary>Registers the host decision service with a fixed connection string.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <returns><paramref name="services"/>.</returns>
    public static IServiceCollection AddCredentialHostPolicy(this IServiceCollection services, string connectionString) =>
        services.AddCredentialHostPolicy(_ => connectionString);

    /// <summary>Registers the Admin list management (Platform API only). The host must also register <see cref="ICredentialHostAudit"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">Resolves the platform connection string when first needed.</param>
    /// <param name="configuration">The host configuration (the platform network lists the entries are checked against).</param>
    /// <returns><paramref name="services"/>.</returns>
    public static IServiceCollection AddCredentialHostListManagement(this IServiceCollection services, Func<IServiceProvider, string> connectionString, IConfiguration configuration)
    {
        services.AddCredentialHostPolicy(connectionString);
        services.TryAddSingleton<ICredentialHostListStore>(sp => new SqlCredentialHostListStore(() => connectionString(sp)));
        services.TryAddSingleton<ICredentialHostPlatformList>(_ => new ConfigurationCredentialHostPlatformList(configuration));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ICredentialHostListService, CredentialHostListService>();
        return services;
    }
}
