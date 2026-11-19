// File: RealImplementationCompositionTests.cs
// Composition tests that resolve the REAL implementations the Data Dev shipped from AddRelationalEngine (the validator, the SQL details reader, the job result store, the
// operational SqlServer provider) and use them: the validator refuses a write, the details reader finds a really seeded revision and answers null for a foreign tenant, the
// provider counts as operational. Without a platform connection string the not-configured details reader stays (every connection is the same not-found).

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using AgentPlatform.RelationalEngine.Tests.Live;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Composition;

/// <summary>Resolves and uses the real implementations from the composition.</summary>
public sealed class RealImplementationCompositionTests
{
    private sealed class StubRegistry : IConnectorRegistry
    {
        public IToolConnector CreateConnector(string connectorType) => throw new KeyNotFoundException("none");

        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    private static ServiceProvider Build(bool withPlatformConnectionString)
    {
        var settings = new Dictionary<string, string?>();
        if (withPlatformConnectionString)
        {
            settings["ConnectionStrings:AgentRunner"] = PlatformSeed.ConnectionString;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConnectorRegistry>(_ => new StubRegistry());
        var rig = new EngineRig();
        services.AddSingleton<IConnectorDefinitionStore>(rig.Definitions);
        services.AddSingleton<IConnectionStore>(rig.Connections);
        services.AddSingleton<IResultArtifactSink>(rig.Sink);
        services.AddSingleton<IRunAttributionReader>(rig.Attribution);
        services.AddRelationalEngine(configuration);
        return services.BuildServiceProvider();
    }

    /// <summary>With a platform connection string the composition registers the real SQL details reader, the job result store, the allow-list validator and the operational provider; they work.</summary>
    [Fact]
    public async Task TheRealImplementationsAreComposedAndWork()
    {
        using var provider = Build(true);

        var reader = provider.GetRequiredService<IRelationalConnectionDetailsReader>();
        var validator = provider.GetRequiredService<IReadOnlyStatementValidator>();
        var store = provider.GetRequiredService<IRelationalJobResultStore>();
        var adapter = Assert.Single(provider.GetServices<IRelationalProvider>());

        Assert.IsType<SqlRelationalConnectionDetailsReader>(reader);
        Assert.IsType<AllowListStatementValidator>(validator);
        Assert.IsType<SqlRelationalJobResultStore>(store);
        Assert.IsType<SqlServerRelationalProvider>(adapter);
        Assert.True(adapter.IsOperational);
        var details = new ConnectionDetails("composed.example.test", 1433, "Lab", EncryptMode.Strict, false, false);
        var (seed, revision) = await PlatformSeed.CreateActiveAsync(details);
        Assert.Equal(details, await reader.FindAsync(seed.TenantId, seed.ConnectionId, revision, default));
        Assert.Null(await reader.FindAsync(Guid.NewGuid(), seed.ConnectionId, revision, default));
        Assert.False(validator.Validate("SELECT 1; DELETE dbo.t", Array.Empty<RelationalParameterDeclaration>(), Array.Empty<RelationalColumnDeclaration>()).IsAccepted);
        Assert.True(validator.Validate("SELECT 1", Array.Empty<RelationalParameterDeclaration>(), Array.Empty<RelationalColumnDeclaration>()).IsAccepted);
    }

    /// <summary>Without a platform connection string the not-configured reader answers every connection with the same not-found and no job store exists, while the validator and provider are still the real ones.</summary>
    [Fact]
    public async Task WithoutAPlatformConnectionStringEverythingIsNotFound()
    {
        using var provider = Build(false);

        var reader = provider.GetRequiredService<IRelationalConnectionDetailsReader>();

        Assert.IsType<NotConfiguredConnectionDetailsReader>(reader);
        Assert.Null(await reader.FindAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default));
        Assert.Null(provider.GetService<IRelationalJobResultStore>());
        Assert.IsType<AllowListStatementValidator>(provider.GetRequiredService<IReadOnlyStatementValidator>());
    }
}
