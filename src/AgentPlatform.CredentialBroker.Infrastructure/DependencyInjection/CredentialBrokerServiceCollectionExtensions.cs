// File: CredentialBrokerServiceCollectionExtensions.cs
// The composition-root-facing registration surface for this component - called from the Api
// project's Program.cs (the only file outside Infrastructure allowed to import an
// Infrastructure namespace, per the Project structure convention). Wires the real EF Core
// DbContext against the real, shared AgentPlatformDev database, the real readers/audit logger,
// the Application services, and - per this chunk's honest environment-limitation instruction -
// the real, functional InMemorySecretBackend as the default ISecretBackend, since no live
// Vault/CyberArk server is reachable here. AddVaultHttpSecretBackend below is provided
// separately for a real deployment to opt into once a real Vault endpoint exists; it is not
// wired by default.

namespace AgentPlatform.CredentialBroker.Infrastructure.DependencyInjection;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Registers the Credential Broker's services against a real, live SQL Server database.</summary>
public static class CredentialBrokerServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="CredentialBrokerDbContext"/>, the read/audit implementations, the
    /// Application-layer services, and the default (in-memory) secret backend.
    /// </summary>
    /// <param name="services">The DI container being configured.</param>
    /// <param name="configuration">
    /// Configuration providing the "CredentialBrokerDatabase" connection string and the
    /// "CredentialBrokerPolicy" section (bound to <see cref="CredentialBrokerPolicyOptions"/>).
    /// </param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind CredentialBrokerPolicyOptions from configuration (falling back to its own
    ///    defaults - 15 minute default TTL, 1 hour hard maximum - if the section is absent).
    /// 2. Register CredentialBrokerDbContext against the configured connection string.
    /// 3. Register the three real EF-backed readers and the real audit logger.
    /// 4. Register TimeProvider.System as the ambient clock, PolicyEvaluatorService and
    ///    CredentialBrokerService as the Application-layer implementations, and
    ///    InMemorySecretBackend as the default ISecretBackend (see this file's header for why).
    /// </remarks>
    public static IServiceCollection AddCredentialBroker(this IServiceCollection services, IConfiguration configuration)
    {
        var policyOptions = new CredentialBrokerPolicyOptions();
        configuration.GetSection(CredentialBrokerPolicyOptions.SectionName).Bind(policyOptions);
        services.AddSingleton(policyOptions);

        var connectionString = configuration.GetConnectionString("CredentialBrokerDatabase")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        services.AddDbContext<CredentialBrokerDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IRunHistoryReader, EfRunHistoryReader>();
        services.AddScoped<ICredentialScopeAuthorizationReader, EfCredentialScopeAuthorizationReader>();
        services.AddScoped<ITenantCredentialQuotaReader, EfTenantCredentialQuotaReader>();
        services.AddScoped<IAuditLogger, EfCredentialAuditLogger>();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IPolicyEvaluator, PolicyEvaluatorService>();
        services.AddScoped<ICredentialBroker, CredentialBrokerService>();

        // Default backend: see this file's header for the honest reason no Vault-backed
        // registration is wired here by default.
        services.AddSingleton<ISecretBackend, InMemorySecretBackend>();

        return services;
    }

    /// <summary>
    /// Opt-in replacement of the default in-memory backend with the real Vault HTTP adapter -
    /// call this AFTER <see cref="AddCredentialBroker"/> in a deployment that has an actual
    /// Vault server reachable. NOT exercised by this chunk's own verification (see
    /// VaultHttpSecretBackend.cs's header) - provided so the shape exists, not as a
    /// production-ready wiring path.
    /// </summary>
    /// <param name="services">The DI container being configured.</param>
    /// <param name="vaultBaseAddress">The base URI of the Vault server (e.g. "https://vault.internal:8200/").</param>
    /// <param name="vaultToken">The Vault auth token to send as X-Vault-Token on every request.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    public static IServiceCollection AddVaultHttpSecretBackend(this IServiceCollection services, Uri vaultBaseAddress, string vaultToken)
    {
        services.AddHttpClient<ISecretBackend, VaultHttpSecretBackend>(client =>
        {
            client.BaseAddress = vaultBaseAddress;
            client.DefaultRequestHeaders.Add("X-Vault-Token", vaultToken);
        });

        return services;
    }
}
