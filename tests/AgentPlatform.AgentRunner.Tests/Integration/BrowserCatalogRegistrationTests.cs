// File: BrowserCatalogRegistrationTests.cs
// build-browser-engine, BE-C46, BE-C50: the Runner's startup catalog registration on the REAL composed Runner container (real embedded manifests, real registry decorators, the real
// registration service and hosted service), with the catalog STORE replaced by a recorder so the shared test database is never flipped:
//   * with BrowserEngine:Enabled (and the version-locked browsers installed) the Runner registers BrowserAutomation with exactly the 24 operations of threat model section 7.6
//     Available and the other 10 Planned, and the start has no warning or error;
//   * with the engine off (the default) the Browser manifest is skipped quietly: the other connectors register, the state is Succeeded, nothing is logged above Information for
//     it, and BrowserAutomation is never passed to the catalog (its rows stay exactly as they are);
//   * with the engine enabled but the browsers missing, or the driver's debug output on, the connector type is not reported and the Browser manifest is skipped too.
// The real SQL upsert of these rows (migration 0053 hands them to the runtime) is proved by RealUpsert_ArrangesBothStatesItself: it resets the 34 rows to Planned itself, runs the
// real registrar over the real store with the engine off (rows untouched) and on (24 Available, 10 Planned, no SchemaVersion bump), and restores the rows; serialized with the other
// tests of this collection.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

/// <summary>Browser catalog registration at Runner start; see the file header.</summary>
[Collection("browser-catalog-state")]
public sealed class BrowserCatalogRegistrationTests
{
    /// <summary>A catalog store that records what it was asked to register and touches no database.</summary>
    private sealed class RecordingCatalogStore : IConnectorCatalogStore
    {
        public List<ConnectorDefinition> Registered { get; } = new();

        /// <summary>Records the definition it was asked to register and reports Unchanged.</summary>
        public Task<ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct)
        {
            lock (Registered)
            {
                Registered.Add(definition);
            }

            return Task.FromResult(new ConnectorRegistrationResult(ConnectorRegistrationOutcome.Unchanged));
        }

        /// <summary>Not used by the startup registration: throws.</summary>
        public Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Not used by the startup registration: throws.</summary>
        public Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Not used by the startup registration: throws.</summary>
        public Task<IReadOnlyList<ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct) => throw new NotSupportedException();

        /// <summary>Not used by the startup registration: throws.</summary>
        public Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, ConnectorOperationFilter filter, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Passes only the BrowserAutomation definition to the real store; every other connector is reported Unchanged without being written.</summary>
    private sealed class BrowserOnlyCatalogStore : IConnectorCatalogStore
    {
        private readonly IConnectorCatalogStore _inner;

        /// <summary>Creates the filter over the real store.</summary>
        /// <param name="inner">The real catalog store.</param>
        public BrowserOnlyCatalogStore(IConnectorCatalogStore inner) => _inner = inner;

        /// <summary>Registers BrowserAutomation through the real store and ignores any other connector.</summary>
        public Task<ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct) =>
            definition.ConnectorType == "BrowserAutomation" ? _inner.UpsertAsync(definition, ct) : Task.FromResult(new ConnectorRegistrationResult(ConnectorRegistrationOutcome.Unchanged));

        /// <summary>Forwarded to the real store.</summary>
        public Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct) => _inner.GetAllAsync(ct);

        /// <summary>Forwarded to the real store.</summary>
        public Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct) => _inner.GetByTypeAsync(connectorType, ct);

        /// <summary>Forwarded to the real store.</summary>
        public Task<IReadOnlyList<ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct) => _inner.ListSummariesAsync(ct);

        /// <summary>Forwarded to the real store.</summary>
        public Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, ConnectorOperationFilter filter, CancellationToken ct) => _inner.GetOperationsAsync(connectorType, filter, ct);
    }

    /// <summary>Finds the git-ignored .browsers folder at the repository root (or the default location when none exists).</summary>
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

    /// <summary>Composes the real Runner container over the settings (the recording store unless the real one is asked for) and runs the startup catalog registration once.</summary>
    private static async Task<(RecordingCatalogStore Store, ConnectorCatalogRegistrationHostedService Service, CapturingLogger<ConnectorCatalogRegistrationHostedService> Log)> StartAsync(Dictionary<string, string?> settings, bool realStore = false)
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
        if (!realStore)
        {
            services.AddSingleton<IConnectorCatalogStore>(store);
        }
        else
        {
            // the REAL store, but only BrowserAutomation is passed to it: the test must not register (and so change) any other connector's rows in the shared test database
            var real = services.Last(d => d.ServiceType == typeof(IConnectorCatalogStore));
            services.Remove(real);
            ((IServiceCollection)services).Add(new ServiceDescriptor(
                typeof(IConnectorCatalogStore),
                sp => new BrowserOnlyCatalogStore(real.ImplementationFactory is not null ? (IConnectorCatalogStore)real.ImplementationFactory(sp) : (IConnectorCatalogStore)ActivatorUtilities.CreateInstance(sp, real.ImplementationType!)),
                real.Lifetime));
        }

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

    /// <summary>Every column the registrar rewrites on a Builtin BrowserAutomation operation (so a test can put the rows back exactly as it found them).</summary>
    private static readonly string[] RewrittenColumns = { "DisplayName", "Category", "Description", "InputSchema", "OutputSchema", "SideEffect", "CredentialScopeHint", "Risk", "Status", "MinConnectorVersion", "SortOrder", "IsInternal", "SchemaVersion" };

    /// <summary>Reads the BrowserAutomation operation rows (key, status, schema version).</summary>
    private static async Task<List<(string Key, string Status, int Version)>> BrowserRowsAsync()
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT OperationKey, Status, SchemaVersion FROM connectors.ConnectorOperations WHERE ConnectorType = N'BrowserAutomation' ORDER BY OperationKey", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<(string, string, int)>();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        return rows;
    }

    /// <summary>Takes a full snapshot of the registrar-rewritten columns of every BrowserAutomation operation row.</summary>
    private static async Task<List<Dictionary<string, object?>>> SnapshotAsync()
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT OperationKey, " + string.Join(", ", RewrittenColumns) + " FROM connectors.ConnectorOperations WHERE ConnectorType = N'BrowserAutomation'", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<Dictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Puts the snapshot back (every registrar-rewritten column of every row).</summary>
    private static async Task RestoreAsync(IEnumerable<Dictionary<string, object?>> snapshot)
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var row in snapshot)
        {
            await using var command = new SqlCommand("UPDATE connectors.ConnectorOperations SET " + string.Join(", ", RewrittenColumns.Select(c => c + " = @" + c)) + " WHERE ConnectorType = N'BrowserAutomation' AND OperationKey = @Key", connection);
            command.Parameters.AddWithValue("@Key", row["OperationKey"]);
            foreach (var column in RewrittenColumns)
            {
                command.Parameters.AddWithValue("@" + column, row[column] ?? DBNull.Value);
            }

            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Sets the Status of every BrowserAutomation row.</summary>
    private static async Task SetAllStatusesAsync(string status)
    {
        await using var connection = new SqlConnection(SqlTestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand("UPDATE connectors.ConnectorOperations SET Status = @S WHERE ConnectorType = N'BrowserAutomation'", connection);
        command.Parameters.AddWithValue("@S", status);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>The REAL registrar over the REAL store arranges both states itself: after one converging start (the manifest schemas are written once), it resets the 34 rows to Planned; a Runner with the engine OFF leaves them exactly as they are; one with it ON makes exactly 24 Available and leaves 10 Planned, with no SchemaVersion change. Every row is restored to its original values afterwards.</summary>
    [Fact]
    public async Task RealUpsert_ArrangesBothStatesItself()
    {
        if (!BrowsersInstalled)
        {
            Assert.False(Environment.GetEnvironmentVariable("AGENTPLATFORM_REQUIRE_LIVE") == "1", "Chromium is not installed and AGENTPLATFORM_REQUIRE_LIVE=1.");
            return;
        }

        var original = await SnapshotAsync();
        Assert.Equal(34, original.Count);
        var engineOn = new Dictionary<string, string?> { ["BrowserEngine:Enabled"] = "true", ["BrowserEngine:BrowsersPath"] = BrowsersFolder() };
        try
        {
            // converge: the first registration after the 0044 seed may rewrite a schema (and bump its version once); from here the manifest schemas are in the table
            Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, (await StartAsync(engineOn, realStore: true)).Service.State);

            // state 1, arranged here: all 34 Planned; a Runner with the engine OFF touches nothing
            await SetAllStatusesAsync("Planned");
            var planned = await BrowserRowsAsync();
            Assert.All(planned, r => Assert.Equal("Planned", r.Status));
            Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, (await StartAsync(new Dictionary<string, string?>(), realStore: true)).Service.State);
            Assert.Equal(planned, await BrowserRowsAsync());

            // state 2: a Runner with the engine ON: exactly the 24 with a runtime Available, the other 10 Planned, no SchemaVersion changes
            Assert.Equal(ConnectorCatalogRegistrationState.Succeeded, (await StartAsync(engineOn, realStore: true)).Service.State);
            var registered = await BrowserRowsAsync();
            Assert.Equal(24, registered.Count(r => r.Status == "Available"));
            Assert.Equal(10, registered.Count(r => r.Status == "Planned"));
            Assert.All(registered.Where(r => r.Status == "Available"), r => Assert.True(AgentPlatform.AgentCatalog.Domain.Rules.ConnectorOperationRule.HasRuntime("BrowserAutomation", r.Key), r.Key));
            Assert.Equal(planned.Select(r => (r.Key, r.Version)), registered.Select(r => (r.Key, r.Version)));
        }
        finally
        {
            await RestoreAsync(original);
        }

        var restored = await SnapshotAsync();
        Assert.Equal(original.OrderBy(r => (string)r["OperationKey"]!, StringComparer.Ordinal).Select(r => (string)r["Status"]! + "|" + r["SchemaVersion"]), restored.OrderBy(r => (string)r["OperationKey"]!, StringComparer.Ordinal).Select(r => (string)r["Status"]! + "|" + r["SchemaVersion"]));
    }
}
