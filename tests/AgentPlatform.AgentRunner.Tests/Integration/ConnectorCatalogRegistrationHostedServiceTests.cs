// File: ConnectorCatalogRegistrationHostedServiceTests.cs
// The Runner's startup registration of its runtime connectors in the connector catalog, on the REAL composed Runner container
// (AddAgentRunnerInfrastructureCore + AddAgentRunnerWorkerHost, with its real IConnectorRegistry, the real embedded HttpApi manifest,
// the real registration service and the real EF store over the test database; the DTF worker itself is never started):
//   * at start the hosted service registers HttpApi (Available request operation, Source Builtin) and a second start is a no-op;
//   * the Runner's own connection string is what the catalog writes to (no silent fallback to the dev database);
//   * the registration service is registered ahead of the DTF worker's hosted service;
//   * failure policy: an unreachable catalog database is retried a bounded number of times, then logged at Error, and StartAsync still
//     completes (the Runner does not crash-loop); a type with no runtime and a runtime with no manifest are logged at Error at once,
//     without retries, and the other connectors are unaffected.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Infrastructure.Registry;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Startup connector registration on the composed Runner container; see the file header.</summary>
public sealed class ConnectorCatalogRegistrationHostedServiceTests
{
    /// <summary>A definition source that supplies nothing, to show a runtime connector without a manifest is refused and logged.</summary>
    private sealed class NoDefinitions : IConnectorDefinitionSource
    {
        /// <inheritdoc/>
        public IReadOnlyList<ConnectorDefinition> GetDefinitions() => Array.Empty<ConnectorDefinition>();
    }

    /// <summary>Builds the real Runner container with the given overrides and returns the hosted service plus its captured log.</summary>
    private static (ServiceProvider Provider, ConnectorCatalogRegistrationHostedService Service, CapturingLogger<ConnectorCatalogRegistrationHostedService> Log) Build(
        Dictionary<string, string?>? settings = null, Action<IServiceCollection>? customize = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"connreg-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"))
            .AddInMemoryCollection(settings ?? new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentRunnerInfrastructureCore(configuration);
        services.AddAgentRunnerWorkerHost();
        var log = new CapturingLogger<ConnectorCatalogRegistrationHostedService>();
        services.AddSingleton<ILogger<ConnectorCatalogRegistrationHostedService>>(log);
        customize?.Invoke(services);
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<ConnectorCatalogRegistrationHostedService>(), log);
    }

    private static async Task<string?> ScalarAsync(string sql)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = new SqlCommand(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString();
    }

    /// <summary>At start the service registers HttpApi into the Runner's own database with its Available request operation, and a second start changes nothing.</summary>
    [Fact]
    public async Task Start_RegistersHttpApi_AndASecondStartIsANoOp()
    {
        var (provider, service, log) = Build();
        await using var _ = provider;

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, service.State);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Equal("Builtin|HttpApi|Available|1", await ScalarAsync(
            @"SELECT r.Source + '|' + r.EngineType + '|' + o.Status + '|' + CAST(CASE WHEN r.TenantId IS NULL THEN 1 ELSE 0 END AS NVARCHAR(5))
              FROM connectors.ConnectorRegistry r INNER JOIN connectors.ConnectorOperations o ON o.ConnectorType = r.ConnectorType
              WHERE r.ConnectorType = N'HttpApi' AND o.OperationKey = N'request';"));
        var versionAfterFirst = await ScalarAsync("SELECT CAST(SchemaVersion AS NVARCHAR(10)) FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request';");

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(ConnectorRegistrationOutcome.Unchanged, service.Results["HttpApi"].Outcome);
        Assert.Equal(versionAfterFirst, await ScalarAsync("SELECT CAST(SchemaVersion AS NVARCHAR(10)) FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'request';"));
    }

    /// <summary>The registration hosted service is registered ahead of the DTF worker's, so a healthy start has the catalog current before runs are dequeued.</summary>
    [Fact]
    public void WorkerHost_RegistersTheCatalogRegistrationBeforeTheDtfWorker()
    {
        var configuration = AgentRunnerTestHostFactory.BuildConfiguration($"connreg-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1");
        var services = new ServiceCollection();
        services.AddAgentRunnerInfrastructureCore(configuration);
        services.AddAgentRunnerWorkerHost();

        var hosted = services.Where(d => d.ServiceType == typeof(IHostedService)).ToList();

        var registration = hosted.FindIndex(d => d.ImplementationFactory is not null);
        var worker = hosted.FindIndex(d => d.ImplementationType == typeof(AgentRunnerWorkerHostedService));
        Assert.True(registration >= 0 && worker >= 0);
        Assert.True(registration < worker, "The catalog registration must start before the DTF worker.");
    }

    /// <summary>An unreachable catalog database is retried a bounded number of times, then logged at Error; StartAsync completes and the Runner is not crash-looped.</summary>
    [Fact]
    public async Task UnreachableCatalog_IsRetriedABoundedNumberOfTimes_ThenLoggedAndTheStartContinues()
    {
        var (provider, service, log) = Build(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentRunner"] = @"Server=.\SRI;Database=AgentPlatformNoSuchDatabase;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=5;",
            ["ConnectorRegistration:MaxAttempts"] = "3",
            ["ConnectorRegistration:InitialDelaySeconds"] = "0"
        });
        await using var _ = provider;

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(ConnectorCatalogRegistrationState.Failed, service.State);
        Assert.Equal(2, log.Entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("HttpApi") && e.Message.Contains("retrying")));
        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("after 3 attempts", error.Message);
        Assert.Empty(service.Results);
    }

    /// <summary>A connector type the Runner cannot construct is refused by the registration (no retries), logged at Error, and nothing is written for it.</summary>
    [Fact]
    public async Task TypeWithNoRuntime_IsRefused_LoggedAtErrorWithoutRetries()
    {
        var (provider, service, log) = Build(
            new Dictionary<string, string?> { ["ConnectorRegistration:MaxAttempts"] = "3", ["ConnectorRegistration:InitialDelaySeconds"] = "0" },
            services => services.AddSingleton<IConnectorRegistry>(new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>())));
        await using var _ = provider;

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(ConnectorCatalogRegistrationState.Failed, service.State);
        Assert.Empty(log.Entries.Where(e => e.Level == LogLevel.Warning));
        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("no runtime registration", error.Message);
        Assert.Empty(service.Results);
    }

    /// <summary>A runtime connector with no manifest cannot be registered: it is logged at Error, and the other connectors still are.</summary>
    [Fact]
    public async Task RuntimeConnectorWithNoManifest_IsLoggedAtError()
    {
        var (provider, service, log) = Build(customize: services => services.AddSingleton<IConnectorDefinitionSource>(new NoDefinitions()));
        await using var _ = provider;

        await service.StartAsync(CancellationToken.None);

        Assert.Equal(ConnectorCatalogRegistrationState.Failed, service.State);
        var error = Assert.Single(log.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("HttpApi", error.Message);
        Assert.Contains("has no manifest", error.Message);
    }
}
