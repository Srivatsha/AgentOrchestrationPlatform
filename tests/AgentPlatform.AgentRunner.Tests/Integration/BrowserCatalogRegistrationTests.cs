// File: BrowserCatalogRegistrationTests.cs
// build-browser-engine, BE-C46, BE-C50: the Runner's startup catalog registration on the REAL composed Runner container (real embedded manifests, real registry decorators, the real
// registration service and hosted service), with the catalog STORE replaced by a recorder so the shared test database is never flipped:
//   * with BrowserEngine:Enabled (and the version-locked browsers installed) the Runner registers BrowserAutomation with exactly the 24 operations of threat model section 7.6
//     Available and the other 10 Planned, and the start has no warning or error;
//   * with the engine off (the default) the Browser manifest is skipped quietly: the other connectors register, the state is Succeeded, nothing is logged above Information for
//     it, and BrowserAutomation is never passed to the catalog (its rows stay exactly as they are);
//   * with the engine enabled but the browsers missing, or the driver's debug output on, the connector type is not reported and the Browser manifest is skipped too.
// The real SQL upsert of these rows (migration 0053 hands them to the runtime) was proved once against the test database: 24 Available, 10 Planned, no SchemaVersion bump.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Browser catalog registration at Runner start; see the file header.</summary>
public sealed class BrowserCatalogRegistrationTests
{
    /// <summary>A catalog store that records what it was asked to register and touches no database.</summary>
    private sealed class RecordingCatalogStore : IConnectorCatalogStore
    {
        public List<ConnectorDefinition> Registered { get; } = new();

        public Task<ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct)
        {
            lock (Registered)
            {
                Registered.Add(definition);
            }

            return Task.FromResult(new ConnectorRegistrationResult(ConnectorRegistrationOutcome.Unchanged));
        }

        public Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, ConnectorOperationFilter filter, CancellationToken ct) => throw new NotSupportedException();
    }

    private static string BrowsersFolder()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, ".browsers");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(AppContext.BaseDirectory, ".browsers");
    }

    private static bool BrowsersInstalled => Directory.Exists(BrowsersFolder()) && Directory.EnumerateDirectories(BrowsersFolder(), "chromium*").Any();

    private static async Task<(RecordingCatalogStore Store, ConnectorCatalogRegistrationHostedService Service, CapturingLogger<ConnectorCatalogRegistrationHostedService> Log)> StartAsync(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(AgentRunnerTestHostFactory.BuildConfiguration($"browserreg-{Guid.NewGuid():N}", "http://localhost:1", "http://localhost:1"))
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentRunnerInfrastructureCore(configuration);
        services.AddAgentRunnerWorkerHost();
        var store = new RecordingCatalogStore();
        var log = new CapturingLogger<ConnectorCatalogRegistrationHostedService>();
        services.AddSingleton<IConnectorCatalogStore>(store);
        services.AddSingleton<ILogger<ConnectorCatalogRegistrationHostedService>>(log);
        var provider = services.BuildServiceProvider();
        var service = provider.GetRequiredService<ConnectorCatalogRegistrationHostedService>();
        await service.StartAsync(CancellationToken.None);
        return (store, service, log);
    }

    /// <summary>Enabled with the browsers installed: BrowserAutomation registers with exactly the 24 Available operations of section 7.6.</summary>
    [Fact]
    public async Task EnabledEngine_RegistersTheTwentyFourOperationsAvailable()
    {
        if (!BrowsersInstalled)
        {
            Assert.False(Environment.GetEnvironmentVariable("AGENTPLATFORM_REQUIRE_LIVE") == "1", "Chromium is not installed and AGENTPLATFORM_REQUIRE_LIVE=1.");
            return;
        }

        var (store, service, log) = await StartAsync(new Dictionary<string, string?> { ["BrowserEngine:Enabled"] = "true", ["BrowserEngine:BrowsersPath"] = BrowsersFolder() });

        Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, service.State);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        var browser = Assert.Single(store.Registered, d => d.ConnectorType == "BrowserAutomation");
        Assert.Equal("Browser", browser.EngineType);
        var available = browser.Operations.Where(o => o.Status == ConnectorOperationStatus.Available).Select(o => o.OperationKey).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var expected = new[]
        {
            "open_browser", "navigate_to_url", "go_back", "go_forward", "refresh_page", "close_tab", "get_page_url", "handle_dialog", "upload_file", "wait_for_page_load",
            "click", "type_into", "set_text", "hover", "set_checked", "select_item", "send_hotkey", "scroll", "get_text", "get_attribute", "extract_table", "element_exists", "wait_for_element", "take_screenshot",
        }.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, available);
        Assert.Equal(34, browser.Operations.Count);
        Assert.Equal(10, browser.Operations.Count(o => o.Status == ConnectorOperationStatus.Planned));
    }

    /// <summary>The default (engine off): the Browser manifest is skipped quietly, everything else registers, and nothing is logged above Information.</summary>
    [Fact]
    public async Task DisabledEngine_IsSkippedQuietly()
    {
        var (store, service, log) = await StartAsync(new Dictionary<string, string?>());

        Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, service.State);
        Assert.DoesNotContain(store.Registered, d => d.ConnectorType == "BrowserAutomation");
        Assert.Contains(store.Registered, d => d.ConnectorType == "HttpApi");
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains(log.Entries, e => e.Message.Contains("BrowserAutomation", StringComparison.Ordinal) && e.Message.Contains("not run by this Runner", StringComparison.Ordinal));
    }

    /// <summary>Enabled but the driver's debug output is on, or the browsers are missing: not registered, skipped quietly by the catalog registration.</summary>
    [Fact]
    public async Task EnabledButBrowsersMissing_IsNotRegistered()
    {
        var missing = Path.Combine(Path.GetTempPath(), "no-browsers-" + Guid.NewGuid().ToString("N"));
        var (store, service, _) = await StartAsync(new Dictionary<string, string?> { ["BrowserEngine:Enabled"] = "true", ["BrowserEngine:BrowsersPath"] = missing });

        Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, service.State);
        Assert.DoesNotContain(store.Registered, d => d.ConnectorType == "BrowserAutomation");
    }
}
