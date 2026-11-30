// File: DefinitionRig.cs
// Shared arrange code for the connector framework's Runner tests (build-connector-framework part 2). One rig is a whole real world: a tenant with an
// author and an approver, a project and an attributed run, a PUBLISHED connector definition and an ACTIVE connection revision in the real SQL tables
// (plain SQL, the way the triggers see them), a real loopback upstream server, a Published definition-backed tool created through the REAL catalog writer
// (with the pin), and the REAL composed Runner container: real SQL stores, real manifest validator, real HTTP engine, real Local artifact store and
// real encryption with a random per-test key. The session provider is the recording double of the other agent tests (so the Credential Broker is never
// called and a refusal can prove "no session"), and the address classifier is the test-only loopback hook; nothing else is faked.
// Queue step 16: the world is the fixed Test Main tenant (its Maker and Checker); every name the rig makes carries the tst- prefix and its projects, workflows, runs and assets are
// removed by id through world.Held.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

/// <summary>Lets the outbound policy accept loopback addresses (test only; see INetworkAddressClassifier).</summary>
internal sealed class AllowLoopbackAddresses : INetworkAddressClassifier
{
    /// <inheritdoc/>
    public bool IsPrivateOrReserved(IPAddress address) => !IPAddress.IsLoopback(address);
}

/// <summary>Collects every log message (formatted text and exception text) so a test can prove a marker never reaches a log.</summary>
internal sealed class CollectingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = new();

    /// <summary>Everything logged so far.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Collector(this);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Collector : ILogger
    {
        private readonly CollectingLoggerProvider _owner;

        public Collector(CollectingLoggerProvider owner) => _owner = owner;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var text = formatter(state, exception) + (state is IEnumerable<KeyValuePair<string, object?>> pairs ? " " + string.Join(' ', pairs.Select(p => p.Value)) : string.Empty) + (exception?.ToString() ?? string.Empty);
            lock (_owner._lines)
            {
                _owner._lines.Add(text);
            }
        }
    }
}

/// <summary>A complete definition-backed tool world over the real implementations.</summary>
internal sealed class DefinitionRig : IAsyncDisposable
{
    private DefinitionRig()
    {
    }

    /// <summary>The tenant and its catalog actors.</summary>
    public required World World { get; init; }

    /// <summary>The real composed container.</summary>
    public required ServiceProvider Provider { get; init; }

    /// <summary>The loopback upstream.</summary>
    public required LoopbackServer Server { get; init; }

    /// <summary>The recording session provider.</summary>
    public required RecordingSessionProvider Sessions { get; init; }

    /// <summary>Everything logged by the container.</summary>
    public required CollectingLoggerProvider Logs { get; init; }

    /// <summary>The project of the run.</summary>
    public Guid ProjectId { get; init; }

    /// <summary>The run (attributed to the project).</summary>
    public Guid RunId { get; init; }

    /// <summary>The definition.</summary>
    public Guid DefinitionId { get; init; }

    /// <summary>The Published definition version.</summary>
    public Guid DefinitionVersionId { get; init; }

    /// <summary>The connection.</summary>
    public Guid ConnectionId { get; init; }

    /// <summary>The Active revision.</summary>
    public Guid RevisionId { get; init; }

    /// <summary>The tool.</summary>
    public Guid ToolId { get; init; }

    /// <summary>The Published tool version.</summary>
    public Guid ToolVersionId { get; init; }

    /// <summary>The tool name the model sees.</summary>
    public string ToolName { get; init; } = string.Empty;

    /// <summary>The tool version as the catalog reader returns it (what the Runner loads).</summary>
    public ToolVersionDefinition Tool { get; init; } = null!;

    /// <summary>The Test Settings lock the rig holds (a rig made with lockSettings), or null.</summary>
    public SqlTestSupport.RowSet? Hold { get; init; }

    /// <summary>The artifact root folder.</summary>
    public string ArtifactRoot { get; init; } = string.Empty;

    /// <summary>The maker user (authored the definition and revisions).</summary>
    public Guid Maker => World.Author.UserId;

    /// <summary>The checker user (published the definition and activated revisions).</summary>
    public Guid Checker => World.Approver.UserId;

    /// <summary>The definition runtime.</summary>
    public DefinitionToolRuntime Runtime => Provider.GetRequiredService<DefinitionToolRuntime>();

    /// <summary>Runs the pinned tool once as the run.</summary>
    /// <param name="argumentsJson">The model's arguments.</param>
    /// <param name="tool">A different tool version to run (defaults to the pinned one).</param>
    /// <returns>The outcome.</returns>
    public Task<DefinitionToolOutcome> CallAsync(string argumentsJson = "{}", ToolVersionDefinition? tool = null) =>
        Runtime.RunAsync(new DefinitionToolCall(World.TenantId, RunId, "node1", tool ?? Tool, argumentsJson), default);

    /// <summary>The manifest the rig publishes: a list operation (query q) and a get_item operation (path id).</summary>
    /// <param name="extraHeader">An extra static header value, or null.</param>
    /// <returns>The manifest JSON.</returns>
    /// <param name="auth">The manifest's auth block (an anonymous object), or null for auth type none.</param>
    /// <param name="listPath">The path of the list operation (default /items).</param>
    public static string Manifest(string? extraHeader = "static-value", object? auth = null, string listPath = "/items") => JsonSerializer.Serialize(new
    {
        manifestVersion = 1, engine = "HttpApi", provider = "generic", version = "1.0.0",
        display = new { name = "Items", description = "Reads items.", iconKey = "http" },
        auth = auth ?? new { type = "none" },
        headers = extraHeader is null ? null : new Dictionary<string, string> { ["X-Static"] = extraHeader },
        connectionParameters = new { type = "object", properties = new { }, additionalProperties = false },
        operations = new object[]
        {
            new { key = "list", displayName = "List", category = "Items", description = "Lists items.", http = new { method = "GET", path = listPath, recordsPath = "/items" }, parameters = new[] { new { name = "q", @in = "query", type = "string", required = false } } },
            new { key = "get_item", displayName = "Get item", category = "Items", description = "One item.", http = new { method = "GET", path = "/items/{id}", recordsPath = string.Empty }, parameters = new[] { new { name = "id", @in = "path", type = "string", required = true } } },
        },
    }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    /// <summary>An upstream body with <paramref name="count"/> item records; the record at <paramref name="markerAt"/> carries <paramref name="marker"/>.</summary>
    /// <param name="count">Number of records.</param>
    /// <param name="marker">Text placed in one record.</param>
    /// <param name="markerAt">Which record carries it (-1 for none).</param>
    /// <returns>The JSON body.</returns>
    public static string Items(int count, string marker = "MARKER", int markerAt = -1) =>
        "{\"items\":[" + string.Join(',', Enumerable.Range(0, count).Select(i => "{\"id\":" + i + ",\"note\":\"" + (i == markerAt ? marker : "n" + i) + "\"}")) + "]}";

    /// <summary>Builds the whole world.</summary>
    /// <param name="handler">The upstream's response script.</param>
    /// <param name="connectionCap">The active revision's MaxRecordsPerCall.</param>
    /// <param name="toolCap">The tool version's cap, or null.</param>
    /// <param name="scope">The credential scope of the connection and the tool, or null for none.</param>
    /// <param name="operationKey">The operation the tool pins.</param>
    /// <param name="engine">The definition's engine (a fake engine proves the in-process registry is authoritative).</param>
    /// <param name="configure">Extra configuration for the container.</param>
    /// <param name="replace">A hook to override registrations after the real composition.</param>
    /// <param name="fixedParametersJson">The tool's fixed parameter values (a JSON object), or null.</param>
    /// <param name="auth">The manifest's auth block (an anonymous object), or null for auth type none.</param>
    /// <param name="useRealSessions">True keeps the REAL session provider the Runner composes (a real Broker lease); false (the default) replaces it with the recording double.</param>
    /// <param name="basePath">The path prefix of the connection's base URL (default /v1).</param>
    /// <param name="listPath">The path of the list operation (default /items).</param>
    /// <param name="upstreamOrigin">An origin to call instead of the rig's loopback server (a real running lab); null uses the loopback server.</param>
    /// <param name="existingWorld">A tenant world created earlier (so a Broker can be started with that tenant's secret first); null creates one.</param>
    /// <param name="lockSettings">True takes the Test Settings lock and builds the rig in that tenant (for a test that stores provider keys or changes tenant settings); disposing the rig removes the keys and releases the lock.</param>
    /// <param name="lockIsolation">True takes the Test Isolation lock and builds the rig in that tenant (for a test that claims the tenant's next pending connection test or counts tenant rows); disposing the rig releases the lock.</param>
    /// <param name="link">True (the default) seeds the approved project link a carried-over connection has: the rig's project to its connection, with the connection's own pair and everything allowed
    /// (build-project-connections D4: without a link the Runner's gate refuses PROJECT_NOT_LINKED); false seeds none.</param>
    /// <returns>The rig.</returns>
    public static async Task<DefinitionRig> CreateAsync(
        Func<HttpListenerContext, SeenRequest, Task> handler, int connectionCap = 1000, int? toolCap = null, string? scope = "invoke", string operationKey = "list",
        string engine = "HttpApi", Dictionary<string, string?>? configure = null, Action<IServiceCollection>? replace = null, string? fixedParametersJson = null,
        object? auth = null, bool useRealSessions = false, string basePath = "/v1", string listPath = "/items", string? upstreamOrigin = null, World? existingWorld = null, bool link = true,
        bool lockSettings = false, bool lockIsolation = false)
    {
        SqlTestSupport.RowSet? held = null;
        if (lockSettings || lockIsolation)
        {
            // A test that stores tenant provider keys (or any tenant-wide setting) owns Test Settings, and a test that claims "the next pending connection test of the tenant" or counts tenant rows
            // owns Test Isolation, for its whole length; the rig releases the lock, and removes the keys, when disposed.
            held = await SqlTestSupport.RowSet.LockAsync(lockSettings ? FixedTestData.TestSettings : FixedTestData.TestIsolation);
            existingWorld = await CreateLockedWorldAsync(held);
        }

        try
        {
            return await CreateCoreAsync(handler, connectionCap, toolCap, scope, operationKey, engine, configure, replace, fixedParametersJson, auth, useRealSessions, basePath, listPath, upstreamOrigin, existingWorld, link, held);
        }
        catch
        {
            if (held is not null)
            {
                await held.DisposeAsync();
            }

            throw;
        }
    }

    /// <summary>Builds the whole world (the body of <see cref="CreateAsync"/>, after the optional Test Settings lock).</summary>
    /// <param name="handler">The upstream's response script.</param>
    /// <param name="connectionCap">The active revision's MaxRecordsPerCall.</param>
    /// <param name="toolCap">The tool version's cap, or null.</param>
    /// <param name="scope">The credential scope.</param>
    /// <param name="operationKey">The operation the tool pins.</param>
    /// <param name="engine">The definition's engine.</param>
    /// <param name="configure">Extra configuration.</param>
    /// <param name="replace">Registration overrides.</param>
    /// <param name="fixedParametersJson">The tool's fixed parameters.</param>
    /// <param name="auth">The manifest's auth block.</param>
    /// <param name="useRealSessions">Keep the real session provider.</param>
    /// <param name="basePath">The base URL path prefix.</param>
    /// <param name="listPath">The list operation path.</param>
    /// <param name="upstreamOrigin">An origin to call instead of the loopback server.</param>
    /// <param name="existingWorld">A world created earlier, or null for the Test Main world.</param>
    /// <param name="link">Whether to seed the approved project link.</param>
    /// <param name="held">The Test Settings lock-holding row set the rig must release when disposed, or null.</param>
    /// <returns>The rig.</returns>
    private static async Task<DefinitionRig> CreateCoreAsync(
        Func<HttpListenerContext, SeenRequest, Task> handler, int connectionCap, int? toolCap, string? scope, string operationKey, string engine, Dictionary<string, string?>? configure,
        Action<IServiceCollection>? replace, string? fixedParametersJson, object? auth, bool useRealSessions, string basePath, string listPath, string? upstreamOrigin, World? existingWorld, bool link,
        SqlTestSupport.RowSet? held)
    {
        var world = existingWorld ?? await CreateWorldAsync();
        if (scope == "invoke")
        {
            // The default scope is made unique to the world (Test Main is shared, and the Broker and the login lookups bind a scope to its destinations); a test that starts a Broker for it uses
            // world.Scope("invoke") too. The scope is put on the platform's allowed list (an HttpApi scope cannot be tenant-registered), so promotion and the connection checks accept it;
            // the row set removes it again.
            scope = world.Scope("invoke");
            await ExecAsync("IF NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = N'HttpApi' AND ScopeName = @S) INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @S);",
                ("@S", scope));
            world.Held.AddAllowedScope("HttpApi", scope);
        }
        await EnsureDefinitionOperationAsync();
        var server = LoopbackServer.Start(handler);
        var (projectId, runId) = await SeedRunAsync(world, projectId: null);
        var definitionId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var connectionId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var manifest = Manifest(auth: auth, listPath: listPath);
        var origin = upstreamOrigin ?? server.Origin;
        var upstreamPort = new Uri(origin).Port;
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, N'generic', N'Items', N'http', @U);",
            ("@D", definitionId), ("@T", world.TenantId), ("@K", FixedTestData.UniqueName("d")), ("@E", engine), ("@U", world.Author.UserId));
        await ExecAsync("INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);",
            ("@V", versionId), ("@D", definitionId), ("@T", world.TenantId), ("@M", manifest), ("@A", world.Author.UserId));
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @P, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @P, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;",
            ("@P", world.Approver.UserId), ("@H", sha), ("@V", versionId));
        await ExecAsync("INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U);",
            ("@C", connectionId), ("@T", world.TenantId), ("@D", definitionId), ("@N", FixedTestData.UniqueName("conn")), ("@U", world.Author.UserId));
        await InsertActiveRevisionAsync(world, connectionId, revisionId, 1, origin + basePath, scope is null ? null : "HttpApi", scope, connectionCap, previousRevisionId: null);
        if (link)
        {
            await SeedLinkAsync(world, connectionId, projectId, scope is null ? null : "HttpApi", scope);
        }

        var tool = await CreateToolAsync(world, versionId, connectionId, operationKey, scope, toolCap, fixedParametersJson);
        var artifactRoot = Path.Combine(Path.GetTempPath(), "runner-artifacts-" + Guid.NewGuid().ToString("N"));
        var logs = new CollectingLoggerProvider();
        var sessions = new RecordingSessionProvider();
        var settings = new Dictionary<string, string?>
        {
            ["Connectors:AllowInsecureHttp"] = "true",
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = artifactRoot,
            ["Artifacts:Encryption:KeyEncryptionKeys:rig"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "rig",
        };
        foreach (var (key, value) in configure ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var configuration = new ConfigurationBuilder()
            .AddConfiguration(BuildConfiguration("http://localhost:1", allowedHost: "localhost"))
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(logs));
        services.AddTestHostEnvironment("Development"); // SE-D04: the Runner reads its environment from IHostEnvironment only
        services.AddAgentRunnerInfrastructureCore(configuration, "Development");
        if (!useRealSessions)
        {
            services.AddSingleton<ISessionProvider>(sessions);
        }

        services.AddSingleton<INetworkAddressClassifier, AllowLoopbackAddresses>();
        replace?.Invoke(services);
        return new DefinitionRig
        {
            World = world, Provider = services.BuildServiceProvider(), Server = server, Sessions = sessions, Logs = logs, ProjectId = projectId, RunId = runId,
            DefinitionId = definitionId, DefinitionVersionId = versionId, ConnectionId = connectionId, RevisionId = revisionId, ToolId = tool.ToolId,
            ToolVersionId = tool.Version.ToolVersionId, ToolName = tool.Version.ToolName, Tool = tool.Version, ArtifactRoot = artifactRoot, Hold = held,
        };
    }

    /// <summary>Seeds one link of a project (or none) to a connection with one Approved revision, through the legal path the triggers allow (Pending by the maker, Approved by the checker).</summary>
    /// <param name="world">The tenant world (its author requests, its approver approves).</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">The project, or null for workflows outside a project.</param>
    /// <param name="targetType">The frozen credential target type, or null for a link with no login.</param>
    /// <param name="scope">The frozen credential scope name, or null.</param>
    /// <param name="dataScope">All (the default) or Selected.</param>
    /// <param name="operations">The operation keys of a Selected revision.</param>
    /// <param name="approved">False leaves the first revision Pending (not a link yet).</param>
    /// <returns>The link id and the revision id.</returns>
    public static async Task<(Guid LinkId, Guid RevisionId)> SeedLinkAsync(World world, Guid connectionId, Guid? projectId, string? targetType, string? scope, string dataScope = "All", string[]? operations = null, bool approved = true)
    {
        var link = Guid.NewGuid();
        var revision = Guid.NewGuid();
        Guid? asset = null;
        if (targetType is not null && scope is not null)
        {
            asset = Guid.NewGuid();
            var loginName = FixedTestData.UniqueName("login");
            world.Held.AddAssets(world.TenantId, loginName);
            await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, NULL, @N, 5, @Ty, @S);",
                ("@A", asset.Value), ("@T", world.TenantId), ("@N", loginName), ("@Ty", targetType), ("@S", scope));
        }

        await ExecAsync("INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, @P, N'Requested', @U);",
            ("@L", link), ("@T", world.TenantId), ("@C", connectionId), ("@P", projectId), ("@U", world.Author.UserId));
        await ExecAsync(
            "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, @Ty, @S, @D, @U);",
            ("@R", revision), ("@L", link), ("@T", world.TenantId), ("@A", asset), ("@Ty", targetType), ("@S", scope), ("@D", dataScope), ("@U", world.Author.UserId));
        foreach (var key in operations ?? Array.Empty<string>())
        {
            await ExecAsync("INSERT INTO connectors.ProjectConnectionLinkOperations (RevisionId, TenantId, OperationKey) VALUES (@R, @T, @K);", ("@R", revision), ("@T", world.TenantId), ("@K", key));
        }

        if (approved)
        {
            await ExecAsync("UPDATE connectors.ProjectConnectionLinkRevisions SET Status = N'Approved', DecidedBy = @B, DecidedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@B", world.Approver.UserId), ("@R", revision));
            await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET ApprovedRevisionId = @R WHERE LinkId = @L;", ("@R", revision), ("@L", link));
        }

        return (link, revision);
    }

    /// <summary>Replaces the rig project's live link by one with another login pair (what re-linking after the connection changed its login does).</summary>
    /// <param name="rig">The rig.</param>
    /// <param name="scope">The new frozen scope name (target type HttpApi).</param>
    /// <returns>A task.</returns>
    public static async Task RelinkAsync(DefinitionRig rig, string scope)
    {
        await ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = SYSUTCDATETIME(), RemovedBy = @U WHERE ConnectionId = @C AND ProjectId = @P AND RemovedAt IS NULL;", ("@U", rig.Checker), ("@C", rig.ConnectionId), ("@P", rig.ProjectId));
        await SeedLinkAsync(rig.World, rig.ConnectionId, rig.ProjectId, "HttpApi", scope);
    }

    /// <summary>Makes sure the HttpApi 'definition' operation exists, as the Runner's registrar will once it runs.</summary>
    public static async Task EnsureDefinitionOperationAsync()
    {
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(SqlTestSupport.ConnectionString);
        await ExecAsync(@"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'HttpApi', N'definition', N'Definition operation', N'Definitions', N'Arranged row standing in for the Runner-registered definition operation.', N'{}', N'{}', N'Read', NULL, N'Normal', N'Available', N'1.0.0', 20, 1, N'Builtin');");
    }

    /// <summary>Inserts an Active revision (superseding the previous one) and moves the connection's pointer, in the order the migration documents.</summary>
    public static async Task InsertActiveRevisionAsync(World world, Guid connectionId, Guid revisionId, int number, string baseUrl, string? targetType, string? scope, int cap, Guid? previousRevisionId)
    {
        await ExecAsync("INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, MaxRecordsPerCall, AuthoredBy) VALUES (@R, @C, @T, @N, N'Draft', @B, @TT, @S, @Cap, @A);",
            ("@R", revisionId), ("@C", connectionId), ("@T", world.TenantId), ("@N", number), ("@B", baseUrl), ("@TT", targetType), ("@S", scope), ("@Cap", cap), ("@A", world.Author.UserId));
        if (previousRevisionId is { } previous)
        {
            await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", ("@C", connectionId));
            await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @R;", ("@R", previous));
        }

        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", world.Approver.UserId), ("@R", revisionId));
        await ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", revisionId), ("@C", connectionId));
    }

    private static async Task<(Guid ToolId, ToolVersionDefinition Version)> CreateToolAsync(World world, Guid versionId, Guid connectionId, string operationKey, string? scope, int? toolCap, string? fixedParametersJson = null)
    {
        var toolId = await world.Author.Tools.CreateToolAsync(new CreateToolRequest(null, FixedTestData.UniqueName("items"), "Reads items."), default);
        var toolVersionId = await world.Author.Tools.SaveDraftVersionAsync(
            toolId,
            new ToolDraft("HttpApi", "{}", "{}", AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.ReadOnly, scope is null ? null : "HttpApi", scope, "definition", new DefinitionPin(versionId, connectionId, operationKey, toolCap, fixedParametersJson)),
            default);
        var rowVersion = (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { toolVersionId }, default)).Single().RowVersion;
        await world.Approver.Tools.PublishToolVersionAsync(toolVersionId, rowVersion);
        return (toolId, (await world.Approver.ToolReader.GetVersionsAsync(world.TenantId, new[] { toolVersionId }, default)).Single());
    }

    /// <summary>The runs <see cref="SeedRunAsync"/> inserted, per world (by its unique suffix), so the rig that owns the world can end them when disposed.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentBag<Guid>> SeededRuns = new();

    /// <summary>Marks the still-open runs a world's rig seeded as Cancelled, so they stop counting against the tenant's active-run quota (Test Main allows 50) while the test process lives.</summary>
    /// <param name="world">The world whose seeded runs are ended.</param>
    /// <returns>A task that completes when the update ran (a SqlException is ignored: the stale-run sweep ends them later).</returns>
    /// <remarks>
    /// Why they survived: the rows are registered in the process-wide ambient row set, which removes them only at process exit, and a seeded run starts (and stays) Running; a long or killed
    /// process therefore left hundreds of non-terminal tst-rig-wf-* runs. Steps: 1. Take (and forget) this world's run ids. 2. Update exactly those runs that are not terminal.
    /// </remarks>
    public static async Task CancelSeededRunsAsync(World world)
    {
        if (!SeededRuns.TryRemove(world.Suffix, out var bag) || bag.IsEmpty)
        {
            return;
        }

        try
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = $"UPDATE execution.RunHistory SET Status = 'Cancelled', CompletedAt = SYSUTCDATETIME() WHERE RunId IN ({string.Join(", ", bag.Select(g => "'" + g.ToString("D") + "'"))}) AND Status NOT IN ('Completed', 'Failed', 'Cancelled');";
            await command.ExecuteNonQueryAsync();
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            // Left to the stale-run sweep (FixedTestData.SweepAsync) of the next process.
        }
    }

    /// <summary>Seeds a project (or uses the given one) and a run of a workflow in it, started by the world's author.</summary>
    /// <param name="world">The world.</param>
    /// <param name="projectId">An existing project, or null to create one.</param>
    /// <returns>The project and the run.</returns>
    public static async Task<(Guid ProjectId, Guid RunId)> SeedRunAsync(World world, Guid? projectId)
    {
        var project = projectId ?? Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        world.Held.AddWorkflow(workflowId);
        world.Held.AddRun(runId);
        SeededRuns.GetOrAdd(world.Suffix, _ => new System.Collections.Concurrent.ConcurrentBag<Guid>()).Add(runId);
        if (projectId is null)
        {
            world.Held.AddProject(project);
            await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 'definition rig', 1, @U, SYSUTCDATETIME());",
                ("@P", project), ("@T", world.TenantId), ("@N", FixedTestData.UniqueName("rig")), ("@U", SqlTestSupport.DevUserId));
        }

        await ExecAsync("INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId) VALUES (@W, @T, @N, 'definition rig', @U, SYSUTCDATETIME(), @P);",
            ("@W", workflowId), ("@T", world.TenantId), ("@N", FixedTestData.UniqueName("rig-wf")), ("@U", SqlTestSupport.DevUserId), ("@P", project));
        await ExecAsync("INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt) VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @U, SYSUTCDATETIME());",
            ("@V", versionId), ("@W", workflowId), ("@U", SqlTestSupport.DevUserId));
        await ExecAsync("INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId) VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @S);",
            ("@R", runId), ("@T", world.TenantId), ("@V", versionId), ("@D", "rig-" + runId.ToString("N")), ("@S", world.Author.UserId));
        return (project, runId);
    }

    /// <summary>Runs a statement against the test database.</summary>
    /// <param name="sql">The parameterised statement.</param>
    /// <param name="parameters">Name and value pairs.</param>
    public static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a query and returns the first value as text.</summary>
    /// <param name="sql">The parameterised query.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The value text.</returns>
    public static async Task<string> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    /// <summary>Stops the upstream, the container and removes the artifact folder; for a rig that holds the Test Settings lock, also removes the tenant's provider keys and releases the lock.</summary>
    /// <returns>A task that completes when everything is released.</returns>
    /// <remarks>Steps: 1. Dispose the upstream and the container. 2. Delete the artifact folder. 3. Cancel the runs the rig's world seeded. 4. When a lock is held (in a finally): delete the provider keys, then dispose the row set (purges rows, resets the tenant, releases the lock).</remarks>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await Server.DisposeAsync();
            await Provider.DisposeAsync();
            if (Directory.Exists(ArtifactRoot))
            {
                Directory.Delete(ArtifactRoot, recursive: true);
            }
        }
        finally
        {
            await CancelSeededRunsAsync(World);
            if (Hold is not null)
            {
                try
                {
                    await ClearProviderKeysAsync(World.TenantId);
                }
                finally
                {
                    await Hold.DisposeAsync();
                }
            }
        }
    }
}
