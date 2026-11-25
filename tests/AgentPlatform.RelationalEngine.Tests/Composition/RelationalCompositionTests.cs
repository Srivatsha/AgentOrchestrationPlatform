// File: RelationalCompositionTests.cs
// The real AddRelationalEngine composition (threat model R35, R49, C7): exactly one login source per host, the connector registry decorated to report
// Relational, the SqlServer stub registered but not operational (so nothing runs through it), the platform's own endpoints refused, the startup check,
// and - against the platform test database named by AGENTPLATFORM_TEST_DATABASE - the REAL catalog registration of the embedded Relational manifest
// through AddAgentToolkit's registry and EF store, proving the three operations are written Available only because this Runner composed the engine.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using AgentPlatform.AgentToolkit.Infrastructure.Manifests;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Wizard;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Catalog;
using AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection;
using AgentPlatform.RelationalEngine.Infrastructure.Login;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.Tests.Composition;

/// <summary>Composition of the engine into a host.</summary>
public sealed class RelationalCompositionTests
{
    private sealed class StubRegistry : IConnectorRegistry
    {
        public IToolConnector CreateConnector(string connectorType) => throw new KeyNotFoundException("none");

        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    /// <summary>The host environment of a test provider (SE-D04: the engine reads it from IHostEnvironment only; a configuration key "environment" decides nothing).</summary>
    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public TestHostEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "RelationalEngine.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private static ServiceProvider Build(Dictionary<string, string?>? settings = null, Action<IServiceCollection>? before = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConnectorRegistry>(_ => new StubRegistry());
        var rig = new EngineRig();
        services.AddSingleton<IConnectorDefinitionStore>(rig.Definitions);
        services.AddSingleton<IConnectionStore>(rig.Connections);
        services.AddSingleton<IResultArtifactSink>(rig.Sink);
        services.AddSingleton<IRunAttributionReader>(rig.Attribution);
        before?.Invoke(services);
        services.AddRelationalEngine(configuration);
        return services.BuildServiceProvider();
    }

    /// <summary>Exactly one login source is registered and resolved per host, and it is the integrated source (R35).</summary>
    [Fact]
    public void SingleLoginSourceRegistered()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConnectorRegistry>(_ => new StubRegistry());
        services.AddRelationalEngine(configuration);

        Assert.Equal(1, services.Count(d => d.ServiceType == typeof(IDatabaseLoginSource)));
        using var provider = Build();
        Assert.IsType<IntegratedSecurityLoginSource>(Assert.Single(provider.GetServices<IDatabaseLoginSource>()));
    }

    /// <summary>A login source registered BEFORE the engine (the Broker source later) replaces the integrated one; still exactly one (R35, section 9.8).</summary>
    [Fact]
    public void ABrokerSourceRegisteredFirstWins()
    {
        using var provider = Build(before: s => s.AddSingleton<IDatabaseLoginSource, RecordingLoginSource>());

        Assert.IsType<RecordingLoginSource>(Assert.Single(provider.GetServices<IDatabaseLoginSource>()));
    }

    /// <summary>The registry decorator reports Relational next to the inner types and never constructs a connector for it.</summary>
    [Fact]
    public void RegistryReportsRelational()
    {
        using var provider = Build();

        var registry = provider.GetRequiredService<IConnectorRegistry>();

        Assert.IsType<RelationalAwareConnectorRegistry>(registry);
        Assert.Equal(new[] { "HttpApi", "Relational" }, registry.GetRegisteredConnectorTypes().OrderBy(t => t).ToArray());
        Assert.Throws<KeyNotFoundException>(() => registry.CreateConnector("Relational"));
    }

    /// <summary>AddRelationalEngine before AddAgentToolkit is a clear configuration error, not a silent skip.</summary>
    [Fact]
    public void RequiresTheToolkitRegistryFirst() =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddRelationalEngine(new ConfigurationBuilder().Build()));

    /// <summary>The SqlServer provider is registered and operational: it counts as a registered provider, so the catalog reports Relational Available and a tool no longer refuses ENGINE_NOT_AVAILABLE for want of a provider (C7).</summary>
    [Fact]
    public void SqlServerProviderIsRegisteredAndOperational()
    {
        using var provider = Build();

        var registered = Assert.Single(provider.GetServices<IRelationalProvider>());

        Assert.IsType<SqlServerRelationalProvider>(registered);
        Assert.True(registered.IsOperational);
        Assert.Equal(new[] { RelationalConstants.SqlServerProvider }, provider.GetRequiredService<IRelationalProviderRegistry>().OperationalProviderNames.ToArray());
    }

    /// <summary>The adapter refuses a null request rather than treating it as a call (it never opens anything for it).</summary>
    [Fact]
    public async Task ProviderRefusesNullRequests()
    {
        var adapter = new SqlServerRelationalProvider();

        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.ExecuteReadAsync(null!, default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.DescribeSchemaAsync(null!, default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.IntrospectAsync(null!, default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.ProbeWriteRightsAsync(null!, default));
        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.TestConnectionAsync(null!, default));
    }

    /// <summary>The wizard descriptor and registry are composed, and the default details reader knows no connection (CONNECTION_NOT_FOUND until the SQL reader is registered).</summary>
    [Fact]
    public async Task DescriptorsAreComposed_AndTheDefaultDetailsReaderKnowsNothing()
    {
        using var provider = Build();

        Assert.NotNull(provider.GetRequiredService<IConnectionEngineDescriptorRegistry>().Find("Relational", "SqlServer"));
        var reader = provider.GetRequiredService<AgentPlatform.RelationalEngine.Application.Details.IRelationalConnectionDetailsReader>();
        Assert.Null(await reader.FindAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default));
    }

    /// <summary>The platform's own database endpoints (from ConnectionStrings) are refused; the retired allow-list keys change nothing: another server is accepted with or without them (R30).</summary>
    [Fact]
    public void PlatformEndpointsAreRefused_AndRetiredListKeysChangeNothing()
    {
        using var provider = Build(new Dictionary<string, string?>
        {
            ["ConnectionStrings:AgentRunner"] = "Server=tcp:platformdb,1433;Database=AgentPlatform;User Id=x;Password=y;",
            ["RelationalEngine:AllowedServers:0"] = "platformdb",
            ["RelationalEngine:AllowedServers:1"] = "customerdb",
        });

        var policy = provider.GetRequiredService<DatabaseTargetPolicy>();

        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, policy.CheckDetails(new ConnectionDetails("platformdb", 1433, "d", EncryptMode.Mandatory, false, true)));
        Assert.Null(policy.CheckDetails(new ConnectionDetails("customerdb", 1433, "d", EncryptMode.Mandatory, false, true)));
        Assert.Equal(new[] { "platformdb:1433" }, PlatformEndpointParser.FromConnectionStrings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:A"] = "Server=tcp:platformdb,1433;Database=x" }).Build()).ToArray());
        Assert.Equal(new[] { "." }, PlatformEndpointParser.FromConnectionStrings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:A"] = @"Server=.\SRI;Database=x;Trusted_Connection=True" }).Build()).ToArray());
    }

    /// <summary>The environment comes from the host (default Production, the safe value); the startup check stops a non-Development host with the opt-in (R35).</summary>
    [Theory]
    [InlineData("Production", true)]
    [InlineData("Staging", true)]
    [InlineData("Development", false)]
    public async Task StartupCheckByEnvironment(string environment, bool throws)
    {
        using var provider = Build(new Dictionary<string, string?> { ["RelationalEngine:AllowIntegratedSecurity"] = "true" }, services => services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(environment)));
        var check = provider.GetServices<IHostedService>().Single(s => s is RelationalEngineStartupCheck);

        if (throws)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(default));
        }
        else
        {
            await check.StartAsync(default);
        }
    }

    /// <summary>SE-D04: a configuration key "environment" = Development decides nothing: with no IHostEnvironment the engine is Production and the startup check stops the opt-in.</summary>
    [Fact]
    public async Task ConfigurationEnvironmentKey_IsIgnored()
    {
        using var provider = Build(new Dictionary<string, string?> { ["RelationalEngine:AllowIntegratedSecurity"] = "true", ["environment"] = "Development" });
        var check = provider.GetServices<IHostedService>().Single(s => s is RelationalEngineStartupCheck);

        await Assert.ThrowsAsync<InvalidOperationException>(() => check.StartAsync(default));
    }

    /// <summary>Without any configuration the environment is Production, so the opt-in alone never enables integrated security.</summary>
    [Fact]
    public async Task DefaultEnvironmentIsProduction()
    {
        using var provider = Build(new Dictionary<string, string?> { ["RelationalEngine:AllowIntegratedSecurity"] = "true" });

        Assert.False(provider.GetRequiredService<RelationalEnvironment>().IsDevelopment);
        var login = await provider.GetRequiredService<IDatabaseLoginSource>().ResolveAsync(new DatabaseLoginRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new DatabaseLoginPurpose.Introspection(Guid.NewGuid())), default);
        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, login.RefusalCode);
    }

    /// <summary>The embedded manifest ships three Available, read-only, non-internal operations for the Relational engine (owner scope, shared edit).</summary>
    [Fact]
    public void EmbeddedManifestDeclaresTheThreeOperations()
    {
        var definition = Assert.Single(new EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == "Relational");

        Assert.Equal("Relational", definition.EngineType);
        Assert.Equal(new[] { "query", "read_table", "describe_schema" }, definition.Operations.OrderBy(o => o.SortOrder).Select(o => o.OperationKey).ToArray());
        Assert.All(definition.Operations, o => Assert.False(o.IsInternal));
        Assert.All(definition.Operations, o => Assert.Equal("Read", o.SideEffect.ToString()));
        Assert.All(definition.Operations, o => Assert.True(AgentPlatform.AgentCatalog.Domain.Rules.ConnectorOperationRule.HasRuntime("Relational", o.OperationKey)));
    }

    /// <summary>Against the real database: the Relational rows are written Available only through a registry that reports Relational, and a Runner without the engine is refused (C7).</summary>
    [Fact]
    public async Task CatalogRegistration_WritesAvailableOnlyForARunnerThatComposesTheEngine()
    {
        var connectionString = TestDatabase.ConnectionString();
        var settings = new Dictionary<string, string?> { ["AgentToolkit:AllowedHosts:0"] = "api.github.com", ["ConnectionStrings:AgentToolkitDatabase"] = connectionString };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var without = new ServiceCollection();
        without.AddLogging();
        without.AddAgentToolkit(configuration, connectionString);
        await using var withoutProvider = without.BuildServiceProvider();
        using (var scope = withoutProvider.CreateScope())
        {
            var definition = withoutProvider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Relational");
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IConnectorRegistrationService>().RegisterAsync(definition, default));
        }

        var with = new ServiceCollection();
        with.AddLogging();
        with.AddAgentToolkit(configuration, connectionString);
        with.AddRelationalEngine(configuration);
        await using var withProvider = with.BuildServiceProvider();
        using (var scope = withProvider.CreateScope())
        {
            var definition = withProvider.GetRequiredService<IConnectorDefinitionSource>().GetDefinitions().Single(d => d.ConnectorType == "Relational");
            await scope.ServiceProvider.GetRequiredService<IConnectorRegistrationService>().RegisterAsync(definition, default);
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT OperationKey + N'|' + Status + N'|' + SideEffect + N'|' + CAST(IsInternal AS NVARCHAR(1)) FROM connectors.ConnectorOperations WHERE ConnectorType = N'Relational' ORDER BY SortOrder;", connection);
        var rows = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add(reader.GetString(0));
            }
        }

        Assert.Equal(new[] { "query|Available|Read|0", "read_table|Available|Read|0", "describe_schema|Available|Read|0" }, rows.ToArray());
    }
}
