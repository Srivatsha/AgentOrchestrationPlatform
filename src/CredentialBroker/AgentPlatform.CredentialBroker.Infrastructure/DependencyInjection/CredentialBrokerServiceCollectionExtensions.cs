// File: CredentialBrokerServiceCollectionExtensions.cs
// The composition-root-facing registration surface for this component - called from the Api
// project's Program.cs (the only file outside Infrastructure allowed to import an
// Infrastructure namespace, per the Project structure convention). Wires the real EF Core
// DbContext against the real, shared AgentPlatformDev database, the real readers/audit logger,
// the Application services, and the ISecretBackend (build-vault-secrets): StoreBackedSecretBackend over the
// shared secrets adapters when the host registered a secret store (AddBrokerSecretStore, called by Program.cs),
// otherwise the in-memory backend - and the in-memory backend ONLY in Development; any other environment
// without a store refuses to start.

namespace AgentPlatform.CredentialBroker.Infrastructure.DependencyInjection;

using AgentPlatform.Audit.Domain;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Options;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Infrastructure.Audit;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;
using AgentPlatform.CredentialBroker.Infrastructure.Reaper;

using AgentPlatform.Secrets.Application;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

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
    /// <param name="environment">The host environment; the in-memory backend is allowed only in Development. Null is treated as Development (tests).</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="InvalidOperationException">No secret store is registered and the environment is not Development.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind CredentialBrokerPolicyOptions from configuration (falling back to its own
    ///    defaults - 15 minute default TTL, 1 hour hard maximum - if the section is absent).
    /// 2. Register CredentialBrokerDbContext against the configured connection string.
    /// 3. Register the three real EF-backed readers, the real audit logger, the real lease store (security.CredentialLeases) and the real
    ///    service-principal reader (tenancy.ServiceAccounts and permissions).
    /// 4. Register TimeProvider.System as the ambient clock, PolicyEvaluatorService, CredentialBrokerService and the lease reaper (plus its
    ///    hosted sweep) as the Application-layer implementations.
    /// 5. ISecretBackend: StoreBackedSecretBackend when a secret store is registered; InMemorySecretBackend in Development otherwise;
    ///    anything else is a refusal to start.
    /// </remarks>
    public static IServiceCollection AddCredentialBroker(this IServiceCollection services, IConfiguration configuration, IHostEnvironment? environment = null)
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
        services.AddScoped<ILeaseStore, EfLeaseStore>();
        services.AddScoped<IProbeTestReader, EfProbeTestReader>();
        services.AddScoped<IProbeRelationalJobReader, EfProbeRelationalJobReader>();
        services.AddScoped<IProbeIntakeReader, EfProbeIntakeReader>(); // build-email-intake EI-C05
        services.AddScoped<IRunLeaseConnectionReader, EfRunLeaseConnectionReader>(); // build-connection-wizard W9: the host of a run lease comes from the connection's Active revision row
        services.AddScoped<IServicePrincipalReader, EfServicePrincipalReader>();
        services.AddScoped<IProjectConnectionLinkReader, EfProjectConnectionLinkReader>(); // build-project-connections D4: fresh, uncached link reads
        services.AddScoped<ProjectLinkPolicy>();

        // Platform audit (build-connector-credentials part 1b): the Broker's event types are registered here, in its own composition; the host must also
        // call AddPlatformAuditing (shared audit component) so IAuditWriter and the catalog exist.
        services.AddSingleton<IAuditEventTypeProvider, BrokerAuditEventTypes>();
        var vaultProviderName = services.Any(d => d.ServiceType == typeof(ISecretStore)) ? (configuration["Secrets:Provider"] is { Length: > 0 } p ? p : "Development") : "InMemory";
        services.AddSingleton(new BrokerAuditOptions(vaultProviderName));
        services.AddSingleton<AuthFailureAuditQueue>(); // CC-F04: bounded background queue for authentication-failure rows
        services.AddSingleton<IAuthFailureAuditQueue>(sp => sp.GetRequiredService<AuthFailureAuditQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<AuthFailureAuditQueue>());
        services.AddSingleton<IBrokerAuditTrail, BrokerAuditTrail>();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IPolicyEvaluator, PolicyEvaluatorService>();
        services.AddScoped<ICredentialBroker, CredentialBrokerService>();
        services.AddScoped<IProbeCredentialBroker, ProbeCredentialBrokerService>();
        services.AddScoped<ILeaseReaper, LeaseReaperService>();
        services.AddHostedService<LeaseReaperHostedService>();

        // build-project-connections R3-B3: the "is this login in the vault?" worker, beside the reaper. The Platform API only queues rows; this is the one component that asks the vault.
        services.AddScoped<IPresenceCheckStore, EfPresenceCheckStore>();
        services.AddScoped<CredentialPresenceService>();
        services.AddHostedService<PresenceCheckHostedService>();

        if (services.Any(d => d.ServiceType == typeof(ISecretStore)))
        {
            services.AddSingleton(sp => new StoreBackedSecretBackend(
                sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<ISecretLeaseStore>(),
                sp.GetService<ILoggerFactory>()?.CreateLogger<StoreBackedSecretBackend>()));
            services.AddSingleton<ISecretBackend>(sp => sp.GetRequiredService<StoreBackedSecretBackend>());
            services.AddSingleton<ISecretPresenceChecker>(sp => sp.GetRequiredService<StoreBackedSecretBackend>()); // SE-R01: the same object decides issuance and existence
        }
        else if (environment is null || environment.IsDevelopment())
        {
            services.AddSingleton<ISecretBackend, InMemorySecretBackend>();
            services.AddSingleton<ISecretPresenceChecker, UnknownSecretPresenceChecker>(); // no vault: every check is Unknown, never Absent
        }
        else
        {
            throw new InvalidOperationException("The Credential Broker has no secret store: configure Secrets:Provider (the in-memory backend is allowed only in Development).");
        }

        return services;
    }

}
