// File: PinnedAgentLoaderTests.cs
// The REAL PinnedAgentLoader (and the executor over it) refusing a pinned agent version whose pins cannot be resolved
// (build-agent-tool-calling, C6 and C8). Over SQL Server, with the real Agent Catalog stores: a pinned tool that has been
// archived, a pinned tool that no longer belongs to the run's tenant, an agent version that is missing, and an agent version
// of another tenant. Each is refused with a clear reason and no model call is made. A third group uses reader doubles for
// the two cases SQL itself cannot produce (the schema forbids a missing or cross-tenant pin and the publish rules forbid a
// provider-unsafe name): a tool version that fails to resolve, and a tool name outside the provider-safe pattern.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Unresolvable pins refused by the real loader; see the file header.</summary>
public sealed class PinnedAgentLoaderTests
{
    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";

    /// <summary>The loader and executor over the real composition, plus the scripted provider for "no model call" checks.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public required World World { get; init; }

        public required PinnedAgentLoader Loader { get; init; }

        public required AgentInvokeNodeExecutor Executor { get; init; }

        public required FakeLlmProviderClient Llm { get; init; }

        public required ServiceProvider Provider { get; init; }

        /// <summary>Disposes the container.</summary>
        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    /// <summary>Builds the real composition.</summary>
    private static async Task<Rig> BuildRigAsync()
    {
        var world = await CreateWorldAsync();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(new RecordingConnectorRegistry());
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
            });
        return new Rig
        {
            World = world,
            Loader = provider.GetRequiredService<PinnedAgentLoader>(),
            Executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            Llm = provider.GetServices<AgentPlatform.LlmGateway.Application.Interfaces.ILlmProviderClient>().OfType<FakeLlmProviderClient>().Single(),
            Provider = provider
        };
    }

    /// <summary>Runs a raw SQL statement against the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>A published agent pinning one published tool.</summary>
    private static async Task<(Guid AgentId, Guid VersionId, Guid ToolId, Guid ToolVersion)> PublishedAgentAsync(World world)
    {
        var (toolId, toolVersion) = await CreateToolAsync(world, "lookup_items", GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(world, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        return (agentId, versionId, toolId, toolVersion);
    }

    /// <summary>The healthy case loads, and carries the version's caps and the tenant maximum.</summary>
    [Fact]
    public async Task HealthyPin_Loads_WithCapsAndTenantMaximum()
    {
        await using var rig = await BuildRigAsync();
        var (agentId, versionId, _, _) = await PublishedAgentAsync(rig.World);

        var loaded = await rig.Loader.LoadAsync(rig.World.TenantId, agentId, versionId, default);

        Assert.NotNull(loaded.Agent);
        Assert.Equal(new AgentToolCallLimits(8, 32), loaded.Agent!.EffectiveToolCallLimits);
        Assert.Equal(new AgentToolCallLimits(8, 32), loaded.Agent.TenantMaximum);
    }

    /// <summary>A pinned tool archived after the agent was published is refused by the loader, and by the executor as a Validation failure with no model call.</summary>
    [Fact]
    public async Task ArchivedPinnedTool_IsRefused_ByLoaderAndExecutor_WithNoModelCall()
    {
        await using var rig = await BuildRigAsync();
        var (agentId, versionId, toolId, _) = await PublishedAgentAsync(rig.World);
        await ArchiveToolAsync(rig.World, toolId);
        var before = rig.Llm.ReceivedRequests.Count;

        var loaded = await rig.Loader.LoadAsync(rig.World.TenantId, agentId, versionId, default);
        var runId = await SeedRunAsync(rig.World.TenantId);
        var result = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, agentId, versionId, "Go."), default);

        Assert.Null(loaded.Agent);
        Assert.Contains("archived", loaded.FailureMessage);
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("archived", result.ErrorMessage);
        Assert.Equal(before, rig.Llm.ReceivedRequests.Count);
    }

    /// <summary>A pinned tool that no longer resolves for the run's tenant (its tool row now belongs to another tenant) is refused with no model call.</summary>
    [Fact]
    public async Task PinnedToolOfAnotherTenant_IsRefused_WithNoModelCall()
    {
        await using var rig = await BuildRigAsync();
        var other = await CreateForeignWorldAsync();
        var (agentId, versionId, toolId, _) = await PublishedAgentAsync(rig.World);
        await ExecAsync("UPDATE agents.Tools SET TenantId = @Other WHERE ToolId = @T", ("@Other", other.TenantId), ("@T", toolId));
        try
        {
            var before = rig.Llm.ReceivedRequests.Count;

            var loaded = await rig.Loader.LoadAsync(rig.World.TenantId, agentId, versionId, default);
            var runId = await SeedRunAsync(rig.World.TenantId);
            var result = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, agentId, versionId, "Go."), default);

            Assert.Null(loaded.Agent);
            Assert.Contains("does not exist for this tenant", loaded.FailureMessage);
            Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
            Assert.Equal(before, rig.Llm.ReceivedRequests.Count);
        }
        finally
        {
            // The tool row goes back to Test Main, so the (unpublished-elsewhere) foreign tenant keeps no catalog row and the cleanup script finds it where it belongs.
            await ExecAsync("UPDATE agents.Tools SET TenantId = @Home WHERE ToolId = @T", ("@Home", rig.World.TenantId), ("@T", toolId));
        }
    }

    /// <summary>A missing agent version, and an agent version of another tenant, are both "does not exist for this tenant".</summary>
    [Fact]
    public async Task MissingAndForeignAgentVersions_AreRefused()
    {
        await using var rig = await BuildRigAsync();
        var other = await CreateForeignWorldAsync(publishes: true); // publishes an agent and a tool there: Test Settings, where the cleanup script removes tst- rows
        var (foreignAgent, foreignVersion, _, _) = await PublishedAgentAsync(other);

        var missing = await rig.Loader.LoadAsync(rig.World.TenantId, Guid.NewGuid(), Guid.NewGuid(), default);
        var foreign = await rig.Loader.LoadAsync(rig.World.TenantId, foreignAgent, foreignVersion, default);

        Assert.Contains("does not exist for this tenant", missing.FailureMessage);
        Assert.Equal(missing.FailureMessage, foreign.FailureMessage);
    }

    /// <summary>The loader exposes the pinned version's contract schemas (ADR 0002); a schema-less version loads with null for both.</summary>
    [Fact]
    public async Task PinnedAgent_ExposesContractSchemas_NullWhenSchemaLess()
    {
        var (withSchemas, agentId, versionId) = LoaderOver(tool: null, versionToolCount: 0, "{\"type\":\"object\"}", "{\"type\":\"string\"}");
        var loaded = await withSchemas.LoadAsync(Guid.NewGuid(), agentId, versionId, default);
        Assert.NotNull(loaded.Agent);
        Assert.Equal("{\"type\":\"object\"}", loaded.Agent!.InputSchemaJson);
        Assert.Equal("{\"type\":\"string\"}", loaded.Agent.OutputSchemaJson);

        var (schemaLess, agentId2, versionId2) = LoaderOver(tool: null, versionToolCount: 0);
        var plain = await schemaLess.LoadAsync(Guid.NewGuid(), agentId2, versionId2, default);
        Assert.NotNull(plain.Agent);
        Assert.Null(plain.Agent!.InputSchemaJson);
        Assert.Null(plain.Agent.OutputSchemaJson);
    }

    /// <summary>A pinned tool whose captured name is outside the provider-safe pattern is refused at run time before any model call (a legacy name the old catalog allowed).</summary>
    [Theory]
    [InlineData("has space")]
    [InlineData("dot.name")]
    [InlineData("a/b")]
    public async Task ProviderUnsafeToolName_IsRefusedByTheLoader(string name)
    {
        var (loader, agentId, versionId) = LoaderOver(Tool(name), versionToolCount: 1);

        var loaded = await loader.LoadAsync(Guid.NewGuid(), agentId, versionId, default);

        Assert.Null(loaded.Agent);
        Assert.Contains("name that does not match", loaded.FailureMessage);
    }

    /// <summary>A pinned tool version that does not come back from the catalog (missing) is refused.</summary>
    [Fact]
    public async Task PinnedToolVersionThatDoesNotResolve_IsRefused()
    {
        var (loader, agentId, versionId) = LoaderOver(tool: null, versionToolCount: 1);

        var loaded = await loader.LoadAsync(Guid.NewGuid(), agentId, versionId, default);

        Assert.Null(loaded.Agent);
        Assert.Contains("does not exist for this tenant", loaded.FailureMessage);
    }

    // ---------------------------------------------------------------- reader doubles

    private static readonly Guid DoubleAgentId = Guid.NewGuid();
    private static readonly Guid DoubleVersionId = Guid.NewGuid();

    /// <summary>Builds a published tool version definition with a given name.</summary>
    private static ToolVersionDefinition Tool(string name) => new(
        Guid.NewGuid(), Guid.NewGuid(), null, name, "d", 1, DefinitionStatus.Published, "HttpApi", GetConfig, QuerySchema,
        ToolSideEffect.ReadOnly, "HttpApi", "invoke", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "0000000000000001");

    /// <summary>Builds a loader over reader doubles that return a published agent version pinning <paramref name="versionToolCount"/> tools and the given tool (or none).</summary>
    private static (PinnedAgentLoader Loader, Guid AgentId, Guid VersionId) LoaderOver(
        ToolVersionDefinition? tool, int versionToolCount, string? inputSchemaJson = null, string? outputSchemaJson = null)
    {
        var toolIds = Enumerable.Range(0, versionToolCount).Select(_ => Guid.NewGuid()).ToList();
        var version = new AgentVersionDefinition(
            DoubleVersionId, DoubleAgentId, null, "double", 1, DefinitionStatus.Published, "x", null, 5, 8000,
            Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, toolIds, "0000000000000001",
            InputSchemaJson: inputSchemaJson, OutputSchemaJson: outputSchemaJson);
        var services = new ServiceCollection();
        services.AddScoped<IAgentCatalogReader>(_ => new AgentReaderDouble(version));
        services.AddScoped<IToolCatalogReader>(_ => new ToolReaderDouble(tool));
        services.AddScoped<ITenantAgentSettingsService>(_ => new SettingsDouble());
        var provider = services.BuildServiceProvider();
        return (new PinnedAgentLoader(provider.GetRequiredService<IServiceScopeFactory>()), DoubleAgentId, DoubleVersionId);
    }

    private sealed class AgentReaderDouble : IAgentCatalogReader
    {
        private readonly AgentVersionDefinition _version;

        /// <summary>Creates the double.</summary>
        public AgentReaderDouble(AgentVersionDefinition version) => _version = version;

        public Task<AgentVersionDefinition?> GetVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken) =>
            Task.FromResult<AgentVersionDefinition?>(_version);

        public Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AgentDetail?> GetAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class ToolReaderDouble : IToolCatalogReader
    {
        private readonly ToolVersionDefinition? _tool;

        /// <summary>Creates the double; a null tool means nothing resolves.</summary>
        public ToolReaderDouble(ToolVersionDefinition? tool) => _tool = tool;

        public Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ToolVersionDefinition>>(_tool is null ? Array.Empty<ToolVersionDefinition>() : new[] { _tool });

        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class SettingsDouble : ITenantAgentSettingsService
    {
        public Task<AgentToolCallSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentToolCallSettings(8, 32, true, 8, 32, null, null));

        public Task<AgentToolCallSettings> SetAsync(Guid tenantId, int maxToolCallsPerResponse, int maxToolCallsPerNode, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null) =>
            throw new NotSupportedException();
    }
}
