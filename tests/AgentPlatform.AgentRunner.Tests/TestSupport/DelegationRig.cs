// File: DelegationRig.cs
// Shared rig of the agents-as-tools tests (build-agents-as-tools, queue step 17.1b-1). It composes the REAL Runner (AddAgentRunnerInfrastructureCore: real catalog stores, real loader, real Harness and LLM Gateway
// pipeline, real RunAgentCalls writer, the Local transport adapter) over OwnerTest, with only the model, the connector and the session provider as doubles (a scripted provider, a recording connector registry and a
// recording session provider), and the REAL agent.delegated audit (AddPlatformAuditing + AddRunnerAuditing over the real audit store). Agents are created and published through the real catalog writers (the fixed Maker
// of Test Main authors, the fixed Checker publishes); delegate pins go through the real draft save, so the real pin rules run.
// Scripted agents are told apart by a marker in their instructions ("[[name]]"), and a script is a function of the agent's marker and what its transcript holds.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Dtos;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ScriptedContractProvider;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>One row of execution.RunAgentCalls as a test reads it.</summary>
/// <param name="CallId">The call.</param>
/// <param name="ParentCallId">The parent call, or null for the root.</param>
/// <param name="AgentVersionId">The version called.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Depth">The depth.</param>
/// <param name="State">The state.</param>
/// <param name="RefusalCode">The code, or null.</param>
/// <param name="InputTokens">Prompt tokens.</param>
/// <param name="OutputTokens">Completion tokens.</param>
/// <param name="Cost">Cost in US dollars.</param>
/// <param name="HasEnded">True when EndedAt is set.</param>
internal sealed record CallRow(Guid CallId, Guid? ParentCallId, Guid AgentVersionId, string Kind, int Depth, string State, string? RefusalCode, int InputTokens, int OutputTokens, decimal Cost, bool HasEnded);

/// <summary>One agent.delegated audit row as a test reads it.</summary>
/// <param name="Outcome">Granted or Denied.</param>
/// <param name="ReasonCode">The refusal code, or null.</param>
/// <param name="Attributes">The attribute JSON.</param>
internal sealed record DelegationAuditRow(string Outcome, string? ReasonCode, string Attributes);

/// <summary>The composed Runner and its doubles.</summary>
internal sealed class DelegationRig : IAsyncDisposable
{
    /// <summary>The submit_result schema every scripted agent uses for its answer.</summary>
    public const string AnswerSchema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"type\":\"string\"}},\"required\":[\"answer\"]}";

    private readonly ServiceProvider _audit;

    private DelegationRig(World world, ServiceProvider provider, ServiceProvider audit, ScriptedContractProvider model, RecordingConnectorRegistry registry, RecordingSessionProvider sessions, SqlTestSupport.RowSet? hold)
    {
        World = world;
        Provider = provider;
        _audit = audit;
        Model = model;
        Registry = registry;
        Sessions = sessions;
        Hold = hold;
    }

    /// <summary>The world (tenant, author, approver).</summary>
    public World World { get; }

    /// <summary>The composed Runner services.</summary>
    public ServiceProvider Provider { get; }

    /// <summary>The scripted model.</summary>
    public ScriptedContractProvider Model { get; }

    /// <summary>The recording connector registry (every tool call that reached a connector).</summary>
    public RecordingConnectorRegistry Registry { get; }

    /// <summary>The recording session provider (every credential session a tool asked for).</summary>
    public RecordingSessionProvider Sessions { get; }

    /// <summary>The Test Settings lock, or null for a rig in Test Main.</summary>
    public SqlTestSupport.RowSet? Hold { get; }

    /// <summary>The script: what the model answers, as a function of the request and the call index. Set it after the agents exist (it needs their tool names).</summary>
    public Func<LlmRequest, int, Reply> Script { get; set; } = (_, _) => Say("no script");

    /// <summary>The real agent.invoke executor.</summary>
    public AgentInvokeNodeExecutor Invoke => Provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single();

    /// <summary>The real agent.router executor.</summary>
    public AgentRouterNodeExecutor Router => Provider.GetServices<INodeExecutor>().OfType<AgentRouterNodeExecutor>().Single();

    /// <summary>Builds the rig.</summary>
    /// <param name="settingsLock">True for a test that changes a tenant setting: the rig then lives in Test Settings under its lock.</param>
    /// <param name="calleeTimeoutSeconds">The per-callee time limit, or null for the default.</param>
    /// <param name="beforeReply">An optional hook awaited before every model reply (to make a model slow).</param>
    /// <param name="configure">An optional hook that may replace registrations of the run-time provider (for example a tool reader double); it never touches the authoring side.</param>
    /// <returns>The rig.</returns>
    /// <remarks>Steps: pick the world (lock Test Settings if asked); compose the real Runner with the doubles; replace the quiet audit by the real one over the real audit store.</remarks>
    public static async Task<DelegationRig> CreateAsync(bool settingsLock = false, int? calleeTimeoutSeconds = null, Func<LlmRequest, int, CancellationToken, Task>? beforeReply = null, Action<IServiceCollection>? configure = null)
    {
        var held = settingsLock ? await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings) : null;
        var world = held is null ? await CreateWorldAsync() : await CreateLockedWorldAsync(held);
        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        DelegationRig? rig = null;
        var model = new ScriptedContractProvider((request, index) => rig!.Script(request, index)) { BeforeReply = beforeReply };
        var auditConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:AgentRunner"] = TestDatabase.ConnectionString(), ["Audit:ChainLockTimeoutMs"] = "25000" }).Build();
        var auditServices = new ServiceCollection();
        auditServices.AddLogging();
        auditServices.AddOptions();
        auditServices.AddSingleton<IConfiguration>(auditConfiguration);
        auditServices.Configure<ServiceAuthOptions>(o => o.ClientId = "agent-runner");
        AgentPlatform.Audit.Infrastructure.AuditServiceCollectionExtensions.AddPlatformAuditing(auditServices, auditConfiguration, "AgentRunner", "agent-runner-worker");
        auditServices.AddRunnerAuditing();
        var audit = auditServices.BuildServiceProvider();

        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(registry);
                services.AddSingleton<ISessionProvider>(sessions);
                ScriptedContractProvider.Replace(services, model);
                services.Replace(ServiceDescriptor.Singleton<IAgentDelegationAudit>(audit.GetRequiredService<IAgentDelegationAudit>()));
                if (calleeTimeoutSeconds is { } seconds)
                {
                    services.Configure<AgentDelegationOptions>(o => o.CalleeTimeoutSeconds = seconds);
                }

                configure?.Invoke(services);
            });
        rig = new DelegationRig(world, provider, audit, model, registry, sessions, held);
        return rig;
    }

    /// <summary>Creates the lookup tool (a read-only HttpApi tool on the allowed "invoke" scope) the scripted agents may call.</summary>
    /// <param name="logicalName">The readable tool name.</param>
    /// <returns>The tool's unique name (what the model sees) and its published version id.</returns>
    public async Task<(string Name, Guid VersionId)> CreateToolAsync(string logicalName)
    {
        var (toolId, versionId) = await AgentInvokeTestSupport.CreateToolAsync(World, logicalName, "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}", QuerySchema);
        return (NameOf(toolId), versionId);
    }

    /// <summary>Creates and publishes an agent that may call other agents.</summary>
    /// <param name="marker">The marker put in its instructions so the script can tell it apart.</param>
    /// <param name="tools">The tool versions it pins.</param>
    /// <param name="delegates">The published agent versions it may call.</param>
    /// <param name="maxIterations">Its own model-turn ceiling.</param>
    /// <param name="caps">Its tool-call caps, or null for the defaults.</param>
    /// <param name="inputSchemaJson">Its input schema (QuerySchema by default).</param>
    /// <returns>The agent id and published version id.</returns>
    public async Task<(Guid AgentId, Guid VersionId)> CreateAgentAsync(
        string marker, IReadOnlyList<Guid>? tools = null, IReadOnlyList<Guid>? delegates = null, int maxIterations = 6, AgentToolCallLimits? caps = null, string? inputSchemaJson = null)
    {
        var agentId = await World.Author.Agents.CreateAgentAsync(new CreateAgentRequest(null, FixedTestData.UniqueName("agent"), "Answers a question for the test."), default);
        var draft = new AgentDraft(
            $"You are a test agent. [[{marker}]]", null, maxIterations, 8000, tools ?? Array.Empty<Guid>(), caps?.MaxToolCallsPerResponse, caps?.MaxToolCallsPerNode,
            inputSchemaJson ?? QuerySchema, AnswerSchema, DelegateVersionIds: delegates);
        var versionId = await World.Author.Agents.SaveDraftVersionAsync(agentId, draft, default);
        await PublishAgentVersionAsync(World, versionId);
        return (agentId, versionId);
    }

    /// <summary>The generated tool name a lead sees for a callee version (from the real Agent Card).</summary>
    /// <param name="versionId">The callee's published version.</param>
    /// <returns>The tool name.</returns>
    public async Task<string> ToolNameOfAsync(Guid versionId)
    {
        await using var scope = Provider.CreateAsyncScope();
        var cards = await scope.ServiceProvider.GetRequiredService<IAgentDelegateCatalog>().GetCardsAsync(World.TenantId, new[] { versionId }, default);
        return AgentCallToolNaming.For(cards.Single());
    }

    /// <summary>Seeds a run and returns its id.</summary>
    /// <returns>The run id.</returns>
    public Task<Guid> NewRunAsync() => SeedRunAsync(World.TenantId);

    /// <summary>Runs the lead as an agent.invoke step with a typed input.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="agentId">The lead agent.</param>
    /// <param name="versionId">The lead version.</param>
    /// <param name="q">The "q" input field.</param>
    /// <param name="nodeId">The node id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The node result.</returns>
    public Task<NodeResult> RunLeadAsync(Guid runId, Guid agentId, Guid versionId, string q = "hello", string nodeId = "agent1", CancellationToken cancellationToken = default) =>
        Invoke.ExecuteAsync(Node(runId, agentId, versionId, q, nodeId), cancellationToken);

    /// <summary>Builds the agent.invoke node context for a typed input.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="q">The "q" input field.</param>
    /// <param name="nodeId">The node id.</param>
    /// <returns>The context.</returns>
    public NodeContext Node(Guid runId, Guid agentId, Guid versionId, string q = "hello", string nodeId = "agent1") =>
        new(runId, World.TenantId, nodeId, "agent.invoke",
            new Dictionary<string, string>
            {
                ["AgentId"] = agentId.ToString(),
                ["AgentVersionId"] = versionId.ToString(),
                ["InputBindingsResolved"] = JsonSerializer.Serialize(new { q }),
            },
            NodeVisitCount: 1, PreviousOutputPayloadJson: null, ExternalEventPayloadJson: null);

    /// <summary>The marker of the agent a request is for.</summary>
    /// <param name="request">The model request.</param>
    /// <returns>The text between [[ and ]] in the system message.</returns>
    public static string MarkerOf(LlmRequest request)
    {
        var system = request.Messages.First(m => m.Role == "system").Content;
        var start = system.IndexOf("[[", StringComparison.Ordinal) + 2;
        return system[start..system.IndexOf("]]", start, StringComparison.Ordinal)];
    }

    /// <summary>True when the agent's transcript already holds a tool result (it has acted this turn sequence).</summary>
    /// <param name="request">The model request.</param>
    /// <returns>True when a tool message is present.</returns>
    public static bool HasToolResult(LlmRequest request) => request.Messages.Any(m => m.Role == "tool");

    /// <summary>A valid envelope for submit_result.</summary>
    /// <param name="answer">The answer text.</param>
    /// <returns>The envelope JSON.</returns>
    public static string Envelope(string answer = "done") => JsonSerializer.Serialize(new { status = "succeeded", summary = "Answered.", result = new { answer } });

    /// <summary>Reads the call rows of a run and node, in start order.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <returns>The rows.</returns>
    public static async Task<IReadOnlyList<CallRow>> RowsAsync(Guid runId, string nodeId = "agent1")
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CallId, ParentCallId, AgentVersionId, Kind, Depth, State, RefusalCode, InputTokens, OutputTokens, Cost, EndedAt FROM execution.RunAgentCalls WHERE RunId = @R AND NodeId = @N ORDER BY Depth, StartedAt, CallId;";
        command.Parameters.AddWithValue("@R", runId);
        command.Parameters.AddWithValue("@N", nodeId);
        var rows = new List<CallRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new CallRow(
                reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4), reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8), reader.GetDecimal(9), !reader.IsDBNull(10)));
        }

        return rows;
    }

    /// <summary>Reads the agent.delegated audit rows of a run, in order.</summary>
    /// <param name="runId">The run.</param>
    /// <returns>The rows.</returns>
    public static async Task<IReadOnlyList<DelegationAuditRow>> AuditAsync(Guid runId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT Outcome, ReasonCode, Attributes FROM audit.AuditEvents WHERE RunId = @r AND EventType = 'agent.delegated' ORDER BY Sequence", connection);
        command.Parameters.AddWithValue("@r", runId);
        var rows = new List<DelegationAuditRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new DelegationAuditRow(Convert.ToString(reader.GetValue(0))!, reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>Parses the step output of a node result.</summary>
    /// <param name="result">The node result.</param>
    /// <returns>The output root element (kept alive by the caller's document).</returns>
    public static JsonDocument OutputOf(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await Provider.DisposeAsync();
        await _audit.DisposeAsync();
        if (Hold is not null)
        {
            await Hold.DisposeAsync();
        }
    }
}

/// <summary>A tool catalog reader double: reports the named tool versions as Write at run time, though they were published ReadOnly (a forged or later-changed catalog row). Everything else is the real reader.</summary>
public sealed class WriteAtRunTimeToolReader : AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader
{
    private readonly AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader _real;
    private readonly ICollection<Guid> _writeVersions;

    /// <summary>Creates the double.</summary>
    /// <param name="real">The real reader.</param>
    /// <param name="writeVersions">The tool versions to report as Write (a live list that may grow after the rig is built).</param>
    public WriteAtRunTimeToolReader(AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader real, ICollection<Guid> writeVersions)
    {
        _real = real;
        _writeVersions = writeVersions; // the live list: a test adds a version after it was published
    }

    /// <summary>The configure hook that swaps the run-time tool reader for this double.</summary>
    /// <param name="writeVersions">The tool versions to report as Write.</param>
    /// <returns>The hook for <see cref="DelegationRig.CreateAsync"/>.</returns>
    /// <remarks>Steps: remove the registered reader; register a scoped factory that builds the real reader and wraps it.</remarks>
    public static Action<IServiceCollection> Install(ICollection<Guid> writeVersions) => services =>
    {
        services.RemoveAll<AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Interfaces.IToolCatalogReader>(sp =>
            new WriteAtRunTimeToolReader(ActivatorUtilities.CreateInstance<AgentPlatform.AgentCatalog.Application.Services.ToolCatalogReader>(sp), writeVersions));
    };

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken) =>
        (await _real.GetVersionsAsync(tenantId, toolVersionIds, cancellationToken))
        .Select(d => _writeVersions.Contains(d.ToolVersionId) ? d with { SideEffect = AgentPlatform.AgentCatalog.Domain.Enums.ToolSideEffect.Write } : d)
        .ToList();

    /// <inheritdoc/>
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => _real.ListAsync(tenantId, projectId, cancellationToken);

    /// <inheritdoc/>
    public Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => _real.GetToolAsync(tenantId, toolId, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) => _real.ListAsync(tenantId, projectId, includeArchived, cancellationToken);

    /// <inheritdoc/>
    public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) => _real.ListPageAsync(tenantId, projectId, includeArchived, page, pageSize, cancellationToken);

    /// <inheritdoc/>
    public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) => _real.FindAgentVersionsPinningToolAsync(tenantId, toolId, cancellationToken);
}
