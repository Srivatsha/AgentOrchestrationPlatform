// File: CredentialHostServiceCollectionExtensions.cs
// The composition surface of the CredentialHosts component. ONLY a host's Program.cs calls this (the project graph keeps every other project off this Infrastructure):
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

    /// <summary>Registers the destination decision service with a fixed connection string.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The platform connection string.</param>
    /// <returns><paramref name="services"/>.</returns>
    public static IServiceCollection AddCredentialHostPolicy(this IServiceCollection services, string connectionString) =>
        services.AddCredentialHostPolicy(_ => connectionString);
}
