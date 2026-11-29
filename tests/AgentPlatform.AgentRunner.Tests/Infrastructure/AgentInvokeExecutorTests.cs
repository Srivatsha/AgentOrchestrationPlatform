// File: AgentInvokeExecutorTests.cs
// Behavioural tests for the agent.invoke executor, run against the REAL composition root, the REAL
// Harness, the REAL pinned-tool dispatcher (PinnedToolBinding), the REAL LLM Gateway with its scripted
// fake provider, and the REAL Agent Catalog over SQL Server. Catalog data is created through the real
// writers with two users (maker-checker). The only doubles are the recording connector registry and
// session provider, used to prove a refused tool call never reaches them and that dispatch uses only
// pinned data. The golden path with the real HttpApiConnector is in AgentInvokeGoldenPathTests.
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Executor-level behaviour: allow-list, dispatch rules, limits, load refusals, alias and cost attribution.</summary>
public sealed class AgentInvokeExecutorTests
{
    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";

    private const string PostConfig = "{\"method\":\"POST\",\"url\":\"https://api.github.com/things\"}";

    /// <summary>The pieces of one test: world, executor, doubles and the scripted provider.</summary>
    private sealed class Rig
    {
        public required World World { get; init; }

        public required AgentInvokeNodeExecutor Executor { get; init; }

        public required RecordingConnectorRegistry Registry { get; init; }

        public required RecordingSessionProvider Sessions { get; init; }

        public required FakeLlmProviderClient Llm { get; init; }

        public required ServiceProvider Provider { get; init; }
    }

    /// <summary>
    /// Builds the rig.
    /// </summary>
    /// <returns>The rig, over the real composition with recording doubles slotted in for connectors and sessions.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create a tenant and two users.
    /// 2. Compose the real runner services, replacing only the connector registry and the session provider.
    /// 3. Resolve the real executor and the scripted provider.
    /// </remarks>
    private static async Task<Rig> BuildRigAsync()
    {
        var world = await CreateWorldAsync();
        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(registry);
                services.AddSingleton<ISessionProvider>(sessions);
            });
        return new Rig
        {
            World = world,
            Executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            Registry = registry,
            Sessions = sessions,
            Llm = provider.GetServices<AgentPlatform.LlmGateway.Application.Interfaces.ILlmProviderClient>().OfType<FakeLlmProviderClient>().Single(),
            Provider = provider
        };
    }

    /// <summary>Builds the scripted tool-call prompt line the fake provider honours (enabled in the test configuration).</summary>
    /// <param name="name">The tool name to call.</param>
    /// <param name="argumentsJson">The arguments object as JSON text.</param>
    /// <param name="repeat">Whether to keep calling after tool results.</param>
    /// <returns>The directive line.</returns>
    private static string Directive(string name, string argumentsJson, bool repeat = false) =>
        "FAKE_TOOL_CALL: " + JsonSerializer.Serialize(new { name, arguments = JsonDocument.Parse(argumentsJson).RootElement, repeat });

    /// <summary>Parses a node result's output payload.</summary>
    /// <param name="result">The node result.</param>
    /// <returns>The output document's root element.</returns>
    private static JsonElement OutputOf(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement;

    /// <summary>Condition 2: a tool name that is not on the pinned allow-list is refused, recorded, fed back as data, and never reaches the connector registry or the session provider.</summary>
    [Theory]
    [InlineData("delete_everything")]
    [InlineData("HttpApi")]
    [InlineData("")]
    public async Task ToolOutsideAllowList_IsRefused_AndNeverReachesConnectorOrSession(string requestedName)
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, UniqueName(), GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Do it.\n" + Directive(requestedName, "{\"q\":\"x\"}")), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal(1, output.GetProperty("refusedToolCalls").GetInt32());
        var call = output.GetProperty("toolCalls")[0];
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains("tool_not_allowed", call.GetProperty("result").GetString());

        Assert.Empty(rig.Registry.Created);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Registry.Connector.Invocations);

        // The refusal reached the model as a typed "tool" message (data), never inside the system or user messages.
        // (Roles intentionally changed by build-agent-tool-calling: it used to be a [tool-result] text segment in one user message.)
        var lastMessages = rig.Llm.ReceivedRequests.Last().Messages;
        var toolMessage = Assert.Single(lastMessages, m => m.Role == "tool");
        Assert.Contains("tool_not_allowed", toolMessage.Content);
        Assert.True(toolMessage.IsToolError);
        Assert.All(lastMessages.Where(m => m.Role != "tool"), m => Assert.DoesNotContain("tool_not_allowed", m.Content));
    }

    /// <summary>Condition 2: malformed or oversized arguments, or arguments trying to set things the schema does not declare (url, host, headers), are refused before any connector or session is created.</summary>
    [Theory]
    [InlineData("{\"q\":5}")]
    [InlineData("{}")]
    [InlineData("{\"q\":\"a\",\"url\":\"http://evil.example/\"}")]
    [InlineData("{\"q\":\"a\",\"headers\":{\"Authorization\":\"x\"}}")]
    [InlineData("[1,2]")]
    public async Task MalformedArguments_AreRefused_BeforeAnyConnectorOrSession(string argumentsJson)
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + Directive("lookup_items", argumentsJson)), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("refused", OutputOf(result).GetProperty("toolCalls")[0].GetProperty("outcome").GetString());
        Assert.Empty(rig.Registry.Created);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Registry.Connector.Invocations);
    }

    /// <summary>Condition 1: an allowed call uses the connector type, credential target and scope of the pinned tool version (not the model's tool name, not a hard-coded scope), the pinned method and URL, and only the schema's slots as query values.</summary>
    [Fact]
    public async Task AllowedTool_DispatchesWithPinnedConnectorScopeAndMapping_Query()
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema, scope: "search");
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + Directive("lookup_items", "{\"q\":\"a b&c=d\",\"limit\":3}")), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(new[] { "HttpApi" }, rig.Registry.Created);
        var open = Assert.Single(rig.Sessions.Opens);
        Assert.Equal("HttpApi", open.TargetType);
        Assert.Equal("search", open.ScopeName);
        Assert.Equal(1, rig.Sessions.CloseCount);

        var invocation = Assert.Single(rig.Registry.Connector.Invocations);
        var sent = JsonDocument.Parse(invocation.ArgumentsJson).RootElement;
        Assert.Equal("GET", sent.GetProperty("method").GetString());
        Assert.Equal("https://api.github.com/search/repositories?q=a%20b%26c%3Dd&limit=3", sent.GetProperty("url").GetString());
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("headers").ValueKind);
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("body").ValueKind);

        // Condition 7: nothing credential-shaped or URL-with-query in the recorded output.
        Assert.DoesNotContain("api.github.com", result.OutputPayloadJson);
        Assert.DoesNotContain("?q=", result.OutputPayloadJson);
    }

    /// <summary>Condition 1: for a POST tool the pinned URL is untouched and the validated arguments become the body.</summary>
    [Fact]
    public async Task AllowedTool_Post_ArgumentsBecomeBody_UrlStaysPinned()
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "create_thing", PostConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + Directive("create_thing", "{\"q\":\"hello\"}")), CancellationToken.None);

        var sent = JsonDocument.Parse(Assert.Single(rig.Registry.Connector.Invocations).ArgumentsJson).RootElement;
        Assert.Equal("POST", sent.GetProperty("method").GetString());
        Assert.Equal("https://api.github.com/things", sent.GetProperty("url").GetString());
        Assert.Equal("{\"q\":\"hello\"}", sent.GetProperty("body").GetString());
    }

    /// <summary>A tool with no credential pointer is refused rather than defaulted to some scope.</summary>
    [Fact]
    public async Task ToolWithoutCredentialScope_IsRefused_NoSession()
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "open_tool", GetConfig, QuerySchema, scope: null);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + Directive("open_tool", "{\"q\":\"x\"}")), CancellationToken.None);

        Assert.Equal("refused", OutputOf(result).GetProperty("toolCalls")[0].GetProperty("outcome").GetString());
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Registry.Created);
    }

    /// <summary>Limits: the agent's MaxIterations ceiling ends the run with the non-retryable Validation category and a message naming the limit.</summary>
    [Fact]
    public async Task IterationCeiling_FailsWithValidationAndClearMessage()
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 2, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + Directive("lookup_items", "{\"q\":\"x\"}", repeat: true)), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("iteration limit of 2", result.ErrorMessage);
        Assert.Equal(2, OutputOf(result).GetProperty("toolCallCount").GetInt32());
    }

    /// <summary>Limits: a prompt that cannot fit the agent's MaxContextTokens fails with Validation, naming the limit, before any model call.</summary>
    [Fact]
    public async Task ContextLimit_FailsWithValidationAndClearMessage()
    {
        var rig = await BuildRigAsync();
        var (agentId, versionId) = await CreateAgentAsync(rig.World, new string('x', 600), null, 5, 40, Array.Empty<Guid>());
        var runId = await SeedRunAsync(rig.World.TenantId);
        var before = rig.Llm.ReceivedRequests.Count;

        var result = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, agentId, versionId, "Go."), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("context limit of 40", result.ErrorMessage);
        Assert.Equal(before, rig.Llm.ReceivedRequests.Count);
    }

    /// <summary>Condition 3: draft, missing, other-tenant, archived and mismatched pins are refused at run time with a Validation failure, and no model call is made.</summary>
    [Fact]
    public async Task PinThatCannotRun_IsRefusedWithValidation()
    {
        var rig = await BuildRigAsync();
        var other = await CreateWorldAsync();
        var (publishedAgent, publishedVersion) = await CreateAgentAsync(rig.World, "ok", null, 5, 8000, Array.Empty<Guid>());
        var (draftAgent, draftVersion) = await CreateAgentAsync(rig.World, "draft", null, 5, 8000, Array.Empty<Guid>(), publish: false);
        var (archivedAgent, archivedVersion) = await CreateAgentAsync(rig.World, "archived", null, 5, 8000, Array.Empty<Guid>());
        await rig.World.Author.Agents.ArchiveAgentAsync(archivedAgent, default);
        var runId = await SeedRunAsync(rig.World.TenantId);
        var before = rig.Llm.ReceivedRequests.Count;

        async Task<NodeResult> Run(Guid tenant, Guid agent, Guid version) =>
            await rig.Executor.ExecuteAsync(Context(runId, tenant, agent, version, "Go."), CancellationToken.None);

        var draft = await Run(rig.World.TenantId, draftAgent, draftVersion);
        var missing = await Run(rig.World.TenantId, publishedAgent, Guid.NewGuid());
        var foreign = await Run(other.TenantId, publishedAgent, publishedVersion);
        var archived = await Run(rig.World.TenantId, archivedAgent, archivedVersion);
        var mismatch = await Run(rig.World.TenantId, Guid.NewGuid(), publishedVersion);

        Assert.Contains("not published", draft.ErrorMessage);
        Assert.Contains("does not exist", missing.ErrorMessage);
        Assert.Contains("does not exist", foreign.ErrorMessage);
        Assert.Contains("archived", archived.ErrorMessage);
        Assert.Contains("does not match", mismatch.ErrorMessage);
        Assert.All(new[] { draft, missing, foreign, archived, mismatch }, r =>
        {
            Assert.Equal(NodeExecutionStatus.Failed, r.Status);
            Assert.Equal(NodeErrorCategory.Validation, r.ErrorCategory);
        });
        Assert.Equal(before, rig.Llm.ReceivedRequests.Count);
    }

    /// <summary>Condition 3: "latest" or a binding in the pin is not resolved; it is a Validation failure.</summary>
    [Theory]
    [InlineData("latest")]
    [InlineData("{{nodes.x.output.v}}")]
    public async Task NonGuidPin_IsValidationFailure(string pin)
    {
        var rig = await BuildRigAsync();
        var context = new NodeContext(Guid.NewGuid(), rig.World.TenantId, "agent1", "agent.invoke",
            new Dictionary<string, string> { ["AgentId"] = Guid.NewGuid().ToString(), ["AgentVersionId"] = pin }, 1, null, null);

        var result = await rig.Executor.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
    }

    /// <summary>The model alias travels to the Gateway and is resolved by its routing table; a null alias keeps the tenant default route; an alias the Gateway does not know fails the step.</summary>
    [Fact]
    public async Task ModelAlias_IsResolvedByGatewayRouting()
    {
        var rig = await BuildRigAsync();
        var (aliasAgent, aliasVersion) = await CreateAgentAsync(rig.World, "alias", "reasoning", 5, 8000, Array.Empty<Guid>());
        var (plainAgent, plainVersion) = await CreateAgentAsync(rig.World, "plain", null, 5, 8000, Array.Empty<Guid>());
        var (unknownAgent, unknownVersion) = await CreateAgentAsync(rig.World, "unknown", "no-such-alias", 5, 8000, Array.Empty<Guid>());
        var runId = await SeedRunAsync(rig.World.TenantId);

        var aliasResult = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, aliasAgent, aliasVersion, "Go.", "nodeA"), CancellationToken.None);
        Assert.Equal("fake-reasoning-v1", rig.Llm.ReceivedRequests.Last().Metadata!["model"]);

        var plainResult = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, plainAgent, plainVersion, "Go.", "nodeB"), CancellationToken.None);
        Assert.Equal("fake-default-v1", rig.Llm.ReceivedRequests.Last().Metadata!["model"]);

        var unknownResult = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, unknownAgent, unknownVersion, "Go.", "nodeC"), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, aliasResult.Status);
        Assert.Equal(NodeExecutionStatus.Succeeded, plainResult.Status);
        Assert.Equal(NodeExecutionStatus.Failed, unknownResult.Status);
        Assert.Contains("model call failed", unknownResult.ErrorMessage);
    }

    /// <summary>Condition 6: the graph node id flows to the Gateway so observability.CostLedger.NodeKey attributes the agent step's tokens to that node, and only that node.</summary>
    [Fact]
    public async Task CostLedger_AttributesAgentStepToItsNode()
    {
        var rig = await BuildRigAsync();
        var (_, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, 5, 8000, new[] { toolVersion });
        var runId = await SeedRunAsync(rig.World.TenantId);

        var result = await rig.Executor.ExecuteAsync(Context(runId, rig.World.TenantId, agentId, versionId, "Go.", "agentStepNode"), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var attributed = await LedgerForNodeAsync(runId, "agentStepNode");
        Assert.Equal(2, attributed.Rows); // the tool-calling turn and the final answer
        Assert.True(attributed.PromptTokens > 0);
        Assert.Equal(0, (await LedgerForNodeAsync(runId, "someOtherNode")).Rows);
    }

    /// <summary>Builds a tool name unique per call, so tests never collide in the shared database.</summary>
    /// <returns>A new tool name.</returns>
    private static string UniqueName() => "tool_" + Guid.NewGuid().ToString("N")[..10];
}
