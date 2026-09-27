// File: AgentRuntimeServiceCollectionExtensions.cs
// The composition-root-facing registration surface for this component. Agent Runtime has no
// Api/Worker host of its own (see this project's own header / the ledger entry recording this
// as a documented Project-structure-convention deviation, the same precedent
// build-multitenancy-library and build-observability-library already established) - it is
// consumed in-process by whatever hosts it (this chunk's own test project today; eventually
// build-agent-runner-executor's Worker). This extension method is the composition-root
// equivalent that host calls from its own Program.cs.

namespace AgentPlatform.AgentRuntime.Infrastructure.DependencyInjection;

using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Options;
using AgentPlatform.AgentRuntime.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Infrastructure.Persistence;
using AgentPlatform.AgentRuntime.Infrastructure.SessionManagement;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Registers Agent Runtime's services against a real Credential Broker endpoint and a real SQL Server database.</summary>
public static class AgentRuntimeServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="AgentRuntimeDbContext"/>, the real HTTP Credential Broker client,
    /// the real session-capacity governor and session recorder, and the real
    /// <see cref="TcpLoopbackSessionProvider"/> for the <c>"server-tcp"</c> target type.
    /// </summary>
    /// <param name="services">The DI container being configured.</param>
    /// <param name="configuration">
    /// Configuration providing "AgentRuntimeDatabase" (connection string), "CredentialBrokerBaseAddress"
    /// (the running Broker Api's base URL), "SessionCapacity" (bound to <see cref="SessionCapacityOptions"/>),
    /// and "SessionRecordingsDirectory" (local directory recording files are written under).
    /// </param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind SessionCapacityOptions from configuration.
    /// 2. Register AgentRuntimeDbContextFactory against the configured connection string - a
    ///    factory, not a scoped context, since multiple sessions may record concurrently.
    /// 3. Register a typed HttpClient for ICredentialBrokerClient pointed at the configured
    ///    Credential Broker base address.
    /// 4. Register TimeProvider.System, the capacity governor, the file+SQL session recorder,
    ///    and TcpLoopbackSessionProvider itself (both as its own type and as ISessionProvider).
    /// </remarks>
    public static IServiceCollection AddAgentRuntime(this IServiceCollection services, IConfiguration configuration)
    {
        var capacityOptions = new SessionCapacityOptions();
        configuration.GetSection(SessionCapacityOptions.SectionName).Bind(capacityOptions);
        services.AddSingleton(capacityOptions);

        var connectionString = configuration.GetConnectionString("AgentRuntimeDatabase")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";
        services.AddDbContextFactory<AgentRuntimeDbContext>(options => options.UseSqlServer(connectionString));

        var brokerBaseAddress = configuration["CredentialBrokerBaseAddress"] ?? "http://localhost:8443";
        services.AddHttpClient<ICredentialBrokerClient, HttpCredentialBrokerClient>(client =>
        {
            client.BaseAddress = new Uri(brokerBaseAddress);
        });

        var recordingsDirectory = configuration["SessionRecordingsDirectory"]
            ?? Path.Combine(Path.GetTempPath(), "AgentPlatform.AgentRuntime.Recordings");
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ISessionCapacityGovernor, SemaphoreSessionCapacityGovernor>();
        services.AddSingleton<ISessionRecorder>(sp => new FileAndSqlSessionRecorder(
            sp.GetRequiredService<IDbContextFactory<AgentRuntimeDbContext>>(),
            recordingsDirectory,
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<FileAndSqlSessionRecorder>>()));
        services.AddSingleton<TcpLoopbackSessionProvider>();
        services.AddSingleton<ISessionProvider>(sp => sp.GetRequiredService<TcpLoopbackSessionProvider>());

        return services;
    }
}
