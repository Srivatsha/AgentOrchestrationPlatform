// File: AgentToolCallingGoldenPathTests.cs
// Golden path for agent tool calling with real provider wire formats (build-agent-tool-calling, C9). The REAL
// AgentInvokeNodeExecutor, Harness, prompt assembler, tool-call parser, pinned tool binding, LlmGatewayClientAdapter,
// LlmGatewayService (redaction, routing, rate limit, breaker, budget, usage ledger), per-project key store on SQL Server,
// per-call key handler and the real Anthropic and OpenAI adapters run against an in-process stub HTTP server on a port
// in 8500-8599 that speaks each provider's wire format. The only doubles are the recording connector and session (so no
// outside network is touched) and the stub provider itself. No real key exists: the keys are test strings stored through
// the real, encrypting key store.
// For each provider the tests prove, from the bytes the stub received: the project key header on EVERY request (never the
// tenant default key, never in a body); system instructions only in the system field/role, the task in a user message,
// the model's tool calls as an assistant message and each tool result as a tool_result block / tool message (never in
// system, never glued into a user string); the typed tool schema; one usage row per model turn carrying project, user and
// key reference; an unknown tool name and a malformed tool call refused as recorded outcomes that never reach the connector
// or session; and the per-response cap refusing the extra calls in one response while every call still gets an answer;
// and (security review, build-library-console) a tenant maximum below the version cap applied end to end, with a refused call
// using up one call of that lowered cap.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Security.Cryptography;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Tool calling through each real adapter against a stub HTTP provider; see the file header.</summary>
public sealed class AgentToolCallingGoldenPathTests
{
    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";
    private const string ProjectKey = "sk-test-golden-project-0123456789";
    private const string DefaultKey = "sk-test-golden-default-0123456789";
    private const string Instructions = "You are the invoice agent.";
    private const string Task = "Find invoice 7.";

    /// <summary>Which provider's wire format the stub speaks.</summary>
    public enum Wire
    {
        /// <summary>Anthropic Messages.</summary>
        Anthropic,

        /// <summary>OpenAI Chat Completions.</summary>
        OpenAi
    }

    /// <summary>What the scripted model does on its first response.</summary>
    private enum Scenario
    {
        /// <summary>Call the pinned tool once, then answer.</summary>
        ToolThenAnswer,

        /// <summary>Call a tool that is not pinned.</summary>
        UnknownTool,

        /// <summary>Call the pinned tool with arguments that are not a JSON object.</summary>
        MalformedArguments,

        /// <summary>Call the pinned tool three times in one response.</summary>
        ThreeCallsInOneResponse,

        /// <summary>Call the pinned tool twice in one response with the SAME id.</summary>
        DuplicateIdInOneResponse,

        /// <summary>Anthropic only: the same tool_use id in turn one and again in turn two, then an answer.</summary>
        DuplicateIdAcrossTurns,

        /// <summary>One response with a call to a tool that is not pinned, then two calls to the pinned tool.</summary>
        UnknownThenTwoPinnedInOneResponse
    }

    /// <summary>Everything one test needs.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public required World World { get; init; }

        public required AgentInvokeNodeExecutor Executor { get; init; }

        public required RecordingConnectorRegistry Registry { get; init; }

        public required RecordingSessionProvider Sessions { get; init; }

        public required StubProviderServer Stub { get; init; }

        public required ServiceProvider Provider { get; init; }

        public required Guid ProjectId { get; init; }

        public required Guid RunId { get; init; }

        public Guid ProjectKeyId { get; set; }

        /// <summary>The Test Settings lock the rig holds (provider keys and the tenant maximum are tenant-wide, so every rig of this class owns the tenant).</summary>
        public required SqlTestSupport.RowSet Hold { get; init; }

        /// <summary>Stops the stub and the container, removes the keys the test stored, and releases the Test Settings lock (its reset also removes the tenant maximum row).</summary>
        /// <returns>A task that completes when everything is released.</returns>
        /// <remarks>Steps: 1. Dispose the stub and the container. 2. Delete the tenant's provider keys. 3. Dispose the row set (purges rows, resets the tenant, releases the lock).</remarks>
        public async ValueTask DisposeAsync()
        {
            await Stub.DisposeAsync();
            await Provider.DisposeAsync();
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

    /// <summary>
    /// Builds the rig for one provider and scenario.
    /// </summary>
    /// <param name="wire">The provider whose wire format the stub speaks.</param>
    /// <param name="scenario">What the scripted model does.</param>
    /// <param name="storeKeys">Whether to store the project key and the tenant default key (false proves a missing key stops the call).</param>
    /// <returns>The rig.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the Test Settings lock and use its Author and Approver, then create a project and a run attributed to that project and the author.
    /// 2. Start the stub on 8500-8599 with the scripted responder for the wire format.
    /// 3. Compose the real runner container with a generated key-encryption key, the alias "standard" routed to the real provider
    ///    adapter, and that adapter's base address pointed at the stub.
    /// 4. Store a project key and a different tenant default key through the real key store.
    /// </remarks>
    private static async Task<Rig> BuildAsync(Wire wire, Scenario scenario, bool storeKeys = true)
    {
        var held = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings);
        try
        {
            return await BuildLockedAsync(wire, scenario, storeKeys, held);
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
    }

    /// <summary>Builds the rig in the locked Test Settings tenant (see <see cref="BuildAsync"/>).</summary>
    /// <param name="wire">The provider whose wire format the stub speaks.</param>
    /// <param name="scenario">What the scripted model does.</param>
    /// <param name="storeKeys">Whether to store the project key and the tenant default key.</param>
    /// <param name="held">The lock-holding row set.</param>
    /// <returns>The rig.</returns>
    /// <remarks>Steps: 1. Build the locked world and seed the run. 2. Start the stub; its scripted body names the world's unique lookup tool instead of the literal "lookup_items". 3. Compose and store the keys.</remarks>
    private static async Task<Rig> BuildLockedAsync(Wire wire, Scenario scenario, bool storeKeys, SqlTestSupport.RowSet held)
    {
        var world = await CreateLockedWorldAsync(held);
        var (projectId, runId) = await SeedAttributedRunAsync(world);
        var toolName = world.ToolName("lookup_items");
        var stub = await StubProviderServer.StartAsync((_, request) =>
        {
            var (status, body) = wire == Wire.Anthropic ? AnthropicResponse(scenario, request) : OpenAiResponse(scenario, request);
            return (status, body.Replace("lookup_items", toolName, StringComparison.Ordinal));
        });
        var providerId = wire == Wire.Anthropic ? "anthropic" : "openai";
        var configuration = new ConfigurationBuilder()
            .AddConfiguration(BuildConfiguration("http://localhost:1"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LlmGateway:ProviderKeys:KeyEncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                [wire == Wire.Anthropic ? "LlmGateway:Anthropic:BaseAddress" : "LlmGateway:OpenAi:BaseAddress"] = stub.BaseAddress.ToString(),
                ["LlmRouting:ModelAliases:standard:0:ProviderId"] = providerId,
                ["LlmRouting:ModelAliases:standard:0:ModelId"] = wire == Wire.Anthropic ? "claude-sonnet-5-5" : "gpt-4o"
            })
            .Build();
        var registry = new RecordingConnectorRegistry();
        var sessions = new RecordingSessionProvider();
        var provider = BuildProvider(configuration, services =>
        {
            services.AddSingleton<IConnectorRegistry>(registry);
            services.AddSingleton<ISessionProvider>(sessions);
        });
        var rig = new Rig
        {
            World = world,
            Executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            Registry = registry,
            Sessions = sessions,
            Stub = stub,
            Provider = provider,
            ProjectId = projectId,
            RunId = runId,
            Hold = held
        };

        if (storeKeys)
        {
            await using var scope = provider.CreateAsyncScope();
            var keys = scope.ServiceProvider.GetRequiredService<IProviderKeyAdminService>();
            await keys.SetAsync(new ProviderKeyScope(world.TenantId, null), providerId, DefaultKey, world.Author.UserId, default);
            rig.ProjectKeyId = (await keys.SetAsync(new ProviderKeyScope(world.TenantId, projectId), providerId, ProjectKey, world.Author.UserId, default)).ProviderKeyId!.Value;
        }

        return rig;
    }

    /// <summary>Seeds a project and a run whose workflow belongs to that project and was started by the world's author.</summary>
    /// <param name="world">The world.</param>
    /// <returns>The project id and run id.</returns>
    private static async Task<(Guid ProjectId, Guid RunId)> SeedAttributedRunAsync(World world)
    {
        var projectId = Guid.NewGuid();
        var workflowId = Guid.NewGuid();
        var versionId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
            VALUES (@P, @T, @PN, 'tool calling golden path', 1, @Dev, SYSUTCDATETIME());
            INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt, ProjectId)
            VALUES (@W, @T, @WN, 'tool calling golden path', @Dev, SYSUTCDATETIME(), @P);
            INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, '{}', HASHBYTES('SHA2_256', '{}'), 'Draft', @Dev, SYSUTCDATETIME());
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, StartedByUserId)
            VALUES (@R, @T, @V, NULL, 'Running', @D, SYSUTCDATETIME(), @S);";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", world.TenantId);
        command.Parameters.AddWithValue("@PN", FixedTestData.UniqueName("golden"));
        command.Parameters.AddWithValue("@Dev", SqlTestSupport.DevUserId);
        command.Parameters.AddWithValue("@W", workflowId);
        command.Parameters.AddWithValue("@WN", FixedTestData.UniqueName("golden-wf"));
        command.Parameters.AddWithValue("@V", versionId);
        command.Parameters.AddWithValue("@R", runId);
        command.Parameters.AddWithValue("@D", $"golden-{runId:N}");
        command.Parameters.AddWithValue("@S", world.Author.UserId);
        await command.ExecuteNonQueryAsync();
        world.Held.AddProject(projectId);
        world.Held.AddWorkflow(workflowId);
        world.Held.AddRun(runId);
        return (projectId, runId);
    }

    // ---------------------------------------------------------------- stub provider scripts

    /// <summary>The Anthropic first-turn tool_use blocks for a scenario, as JSON text.</summary>
    private static string AnthropicToolUse(Scenario scenario) => scenario switch
    {
        Scenario.UnknownTool => """[{"type":"tool_use","id":"toolu_g1","name":"delete_everything","input":{}}]""",
        Scenario.MalformedArguments => """[{"type":"tool_use","id":"toolu_g1","name":"lookup_items","input":["not","an","object"]}]""",
        Scenario.ThreeCallsInOneResponse => """
            [{"type":"tool_use","id":"toolu_g1","name":"lookup_items","input":{"q":"a"}},
             {"type":"tool_use","id":"toolu_g2","name":"lookup_items","input":{"q":"b"}},
             {"type":"tool_use","id":"toolu_g3","name":"lookup_items","input":{"q":"c"}}]
            """,
        Scenario.DuplicateIdInOneResponse => """
            [{"type":"tool_use","id":"toolu_dup","name":"lookup_items","input":{"q":"a"}},
             {"type":"tool_use","id":"toolu_dup","name":"lookup_items","input":{"q":"b"}}]
            """,
        Scenario.DuplicateIdAcrossTurns => """[{"type":"tool_use","id":"toolu_same","name":"lookup_items","input":{"q":"a"}}]""",
        Scenario.UnknownThenTwoPinnedInOneResponse => """
            [{"type":"tool_use","id":"toolu_u1","name":"delete_everything","input":{}},
             {"type":"tool_use","id":"toolu_u2","name":"lookup_items","input":{"q":"a"}},
             {"type":"tool_use","id":"toolu_u3","name":"lookup_items","input":{"q":"b"}}]
            """,
        _ => """[{"type":"tool_use","id":"toolu_g1","name":"lookup_items","input":{"q":"invoice 7"}}]"""
    };

    /// <summary>Answers an Anthropic Messages request like a scripted model: tool calls until a tool_result is present, then text.</summary>
    private static (int Status, string Body) AnthropicResponse(Scenario scenario, StubRequest request)
    {
        using var document = JsonDocument.Parse(request.Body);
        var resultBlocks = document.RootElement.GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
            .SelectMany(m => m.GetProperty("content").EnumerateArray())
            .Count(b => b.GetProperty("type").GetString() == "tool_result");
        var hasResult = scenario == Scenario.DuplicateIdAcrossTurns ? resultBlocks >= 2 : resultBlocks >= 1;
        return hasResult
            ? (200, """{"content":[{"type":"text","text":"Invoice 7 found."}],"stop_reason":"end_turn","usage":{"input_tokens":70,"output_tokens":9}}""")
            : (200, "{\"content\":[{\"type\":\"text\",\"text\":\"Looking it up.\"}," + AnthropicToolUse(scenario)[1..^1] + "],\"stop_reason\":\"tool_use\",\"usage\":{\"input_tokens\":50,\"output_tokens\":20}}");
    }

    /// <summary>The OpenAI first-turn tool_calls for a scenario, as JSON text.</summary>
    private static string OpenAiToolCalls(Scenario scenario) => scenario switch
    {
        Scenario.UnknownTool => """[{"id":"call_g1","type":"function","function":{"name":"delete_everything","arguments":"{}"}}]""",
        Scenario.MalformedArguments => """[{"id":"call_g1","type":"function","function":{"name":"lookup_items","arguments":"{oops"}}]""",
        Scenario.ThreeCallsInOneResponse => """
            [{"id":"call_g1","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"a\"}"}},
             {"id":"call_g2","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"b\"}"}},
             {"id":"call_g3","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"c\"}"}}]
            """,
        Scenario.DuplicateIdInOneResponse => """
            [{"id":"call_dup","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"a\"}"}},
             {"id":"call_dup","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"b\"}"}}]
            """,
        Scenario.UnknownThenTwoPinnedInOneResponse => """
            [{"id":"call_u1","type":"function","function":{"name":"delete_everything","arguments":"{}"}},
             {"id":"call_u2","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"a\"}"}},
             {"id":"call_u3","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"b\"}"}}]
            """,
        _ => """[{"id":"call_g1","type":"function","function":{"name":"lookup_items","arguments":"{\"q\":\"invoice 7\"}"}}]"""
    };

    /// <summary>Answers an OpenAI Chat Completions request like a scripted model: tool_calls until a tool message is present, then text.</summary>
    private static (int Status, string Body) OpenAiResponse(Scenario scenario, StubRequest request)
    {
        using var document = JsonDocument.Parse(request.Body);
        var hasResult = document.RootElement.GetProperty("messages").EnumerateArray().Any(m => m.GetProperty("role").GetString() == "tool");
        return hasResult
            ? (200, """{"choices":[{"message":{"role":"assistant","content":"Invoice 7 found."},"finish_reason":"stop"}],"usage":{"prompt_tokens":70,"completion_tokens":9}}""")
            : (200, "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":" + OpenAiToolCalls(scenario) + "},\"finish_reason\":\"tool_calls\"}],\"usage\":{\"prompt_tokens\":50,\"completion_tokens\":20}}");
    }

    // ---------------------------------------------------------------- shared assertions and runs

    /// <summary>Publishes the lookup tool and an agent pinning it, then runs the node once.</summary>
    private static async Task<NodeResult> RunAsync(Rig rig, AgentToolCallLimits? caps = null, (int PerResponse, int PerNode)? tenantMaximum = null)
    {
        var (_, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema, scope: "search");
        var (agentId, versionId) = await CreateAgentAsync(rig.World, Instructions, "standard", 5, 8000, new[] { toolVersion }, caps: caps);
        if (tenantMaximum is { } maximum)
        {
            // Lowered after the version is published, as an administrator would: the version itself is not edited.
            await SetTenantMaximumAsync(rig.World, maximum.PerResponse, maximum.PerNode);
        }

        return await rig.Executor.ExecuteAsync(Context(rig.RunId, rig.World.TenantId, agentId, versionId, Task), CancellationToken.None);
    }

    /// <summary>Parses a node result's output payload.</summary>
    private static JsonElement OutputOf(NodeResult result) => JsonDocument.Parse(result.OutputPayloadJson!).RootElement;

    /// <summary>Asserts the project key, and only the project key, was the credential on every request, and that no body carries a key.</summary>
    private static void AssertProjectKeyOnEveryRequest(Rig rig, Wire wire)
    {
        Assert.NotEmpty(rig.Stub.Requests);
        foreach (var request in rig.Stub.Requests)
        {
            if (wire == Wire.Anthropic)
            {
                Assert.Equal(ProjectKey, request.ApiKeyHeader);
                Assert.Null(request.AuthorizationHeader);
            }
            else
            {
                Assert.Equal("Bearer " + ProjectKey, request.AuthorizationHeader);
                Assert.Null(request.ApiKeyHeader);
            }

            Assert.DoesNotContain(ProjectKey, request.Body);
            Assert.DoesNotContain(DefaultKey, request.Body);
        }
    }

    /// <summary>Reads the usage rows of the run, oldest first.</summary>
    private static async Task<List<(Guid? ProjectId, Guid? UserId, Guid? KeyRef, int PromptTokens)>> LedgerAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ProjectId, UserId, ProviderKeyRef, PromptTokens FROM observability.CostLedger WHERE RunId = @R ORDER BY RecordedAt, PromptTokens;";
        command.Parameters.AddWithValue("@R", runId);
        var rows = new List<(Guid?, Guid?, Guid?, int)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.IsDBNull(0) ? null : reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetGuid(2), reader.GetInt32(3)));
        }

        return rows;
    }

    // ---------------------------------------------------------------- golden paths

    /// <summary>Anthropic: a full tool-calling run over the wire, with the key header, separate roles, the typed schema and one usage row per turn.</summary>
    [Fact]
    public async Task Anthropic_GoldenPath_KeyOnEveryRequest_SeparateRoles_UsagePerTurn()
    {
        await using var rig = await BuildAsync(Wire.Anthropic, Scenario.ToolThenAnswer);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("Invoice 7 found.", OutputOf(result).GetProperty("turnText").GetString());
        Assert.Equal(1, OutputOf(result).GetProperty("toolCallCount").GetInt32());
        Assert.All(rig.Stub.Requests, r => Assert.Equal("/v1/messages", r.Path));
        Assert.Equal(2, rig.Stub.Requests.Count);
        AssertProjectKeyOnEveryRequest(rig, Wire.Anthropic);

        var first = JsonDocument.Parse(rig.Stub.Requests[0].Body).RootElement;
        Assert.Equal(Instructions, first.GetProperty("system")[0].GetProperty("text").GetString());
        Assert.Equal(rig.World.ToolName("lookup_items"), first.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal("string", first.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("properties").GetProperty("q").GetProperty("type").GetString());
        var firstMessages = first.GetProperty("messages");
        Assert.Equal(1, firstMessages.GetArrayLength());
        Assert.Equal("user", firstMessages[0].GetProperty("role").GetString());
        Assert.Equal(Task, firstMessages[0].GetProperty("content")[0].GetProperty("text").GetString()); // the last message is sent as a cached text block

        var second = JsonDocument.Parse(rig.Stub.Requests[1].Body).RootElement;
        Assert.Equal(Instructions, second.GetProperty("system")[0].GetProperty("text").GetString());
        var messages = second.GetProperty("messages");
        Assert.Equal(new[] { "user", "assistant", "user" }, messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()).ToArray());
        Assert.Equal("toolu_g1", messages[1].GetProperty("content").EnumerateArray().Single(b => b.GetProperty("type").GetString() == "tool_use").GetProperty("id").GetString());
        var toolResult = messages[2].GetProperty("content")[0];
        Assert.Equal("tool_result", toolResult.GetProperty("type").GetString());
        Assert.Equal("toolu_g1", toolResult.GetProperty("tool_use_id").GetString());
        Assert.Contains("recorded", toolResult.GetProperty("content").GetString());
        Assert.DoesNotContain("recorded", second.GetProperty("system")[0].GetProperty("text").GetString());
        Assert.DoesNotContain("recorded", messages[0].GetProperty("content").GetString());

        Assert.Single(rig.Registry.Connector.Invocations);
        var ledger = await LedgerAsync(rig.RunId);
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, row =>
        {
            Assert.Equal(rig.ProjectId, row.ProjectId);
            Assert.Equal(rig.World.Author.UserId, row.UserId);
            Assert.Equal(rig.ProjectKeyId, row.KeyRef);
        });
    }

    /// <summary>OpenAI: a full tool-calling run over the wire, with the key header, separate roles, the typed schema and one usage row per turn.</summary>
    [Fact]
    public async Task OpenAi_GoldenPath_KeyOnEveryRequest_SeparateRoles_UsagePerTurn()
    {
        await using var rig = await BuildAsync(Wire.OpenAi, Scenario.ToolThenAnswer);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("Invoice 7 found.", OutputOf(result).GetProperty("turnText").GetString());
        Assert.All(rig.Stub.Requests, r => Assert.Equal("/v1/chat/completions", r.Path));
        Assert.Equal(2, rig.Stub.Requests.Count);
        AssertProjectKeyOnEveryRequest(rig, Wire.OpenAi);

        var first = JsonDocument.Parse(rig.Stub.Requests[0].Body).RootElement;
        Assert.Equal(rig.World.ToolName("lookup_items"), first.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        var firstMessages = first.GetProperty("messages");
        Assert.Equal(new[] { "system", "user" }, firstMessages.EnumerateArray().Select(m => m.GetProperty("role").GetString()).ToArray());
        Assert.Equal(Instructions, firstMessages[0].GetProperty("content").GetString());
        Assert.Equal(Task, firstMessages[1].GetProperty("content").GetString());

        var messages = JsonDocument.Parse(rig.Stub.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(new[] { "system", "user", "assistant", "tool" }, messages.EnumerateArray().Select(m => m.GetProperty("role").GetString()).ToArray());
        Assert.Equal("call_g1", messages[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("call_g1", messages[3].GetProperty("tool_call_id").GetString());
        Assert.Contains("recorded", messages[3].GetProperty("content").GetString());
        Assert.DoesNotContain("recorded", messages[0].GetProperty("content").GetString());
        Assert.DoesNotContain("recorded", messages[1].GetProperty("content").GetString());

        Assert.Single(rig.Registry.Connector.Invocations);
        var ledger = await LedgerAsync(rig.RunId);
        Assert.Equal(2, ledger.Count);
        Assert.All(ledger, row =>
        {
            Assert.Equal(rig.ProjectId, row.ProjectId);
            Assert.Equal(rig.World.Author.UserId, row.UserId);
            Assert.Equal(rig.ProjectKeyId, row.KeyRef);
        });
    }

    /// <summary>An unknown tool name from a real provider is refused before dispatch (no connector, no session) and reported back to the model as an error result.</summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task UnknownTool_IsRefused_NeverReachesConnectorOrSession(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.UnknownTool);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal(1, output.GetProperty("refusedToolCalls").GetInt32());
        Assert.Contains("tool_not_allowed", output.GetProperty("toolCalls")[0].GetProperty("result").GetString());
        Assert.Empty(rig.Registry.Created);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Registry.Connector.Invocations);
        var secondBody = rig.Stub.Requests[1].Body;
        Assert.Contains("tool_not_allowed", secondBody);
        AssertProjectKeyOnEveryRequest(rig, wire);
    }

    /// <summary>A malformed tool call from a real provider is refused as a recorded outcome, never dispatched, and the model is told.</summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task MalformedToolCall_IsRefusedAndRecorded_NeverDispatched(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.MalformedArguments);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var call = OutputOf(result).GetProperty("toolCalls")[0];
        Assert.Equal("refused", call.GetProperty("outcome").GetString());
        Assert.Contains("tool_call_malformed", call.GetProperty("result").GetString());
        Assert.Empty(rig.Registry.Created);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Contains("tool_call_malformed", rig.Stub.Requests[1].Body);
    }

    /// <summary>The per-response cap of the pinned version refuses the calls beyond it in ONE response, while every call (run or refused) still gets its own result on the wire.</summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task PerResponseCap_RefusesTheExtraCalls_AndEveryCallGetsAResult(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.ThreeCallsInOneResponse);

        var result = await RunAsync(rig, new AgentToolCallLimits(2, 10));

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal(3, output.GetProperty("toolCallCount").GetInt32());
        Assert.Equal(1, output.GetProperty("refusedToolCalls").GetInt32());
        Assert.Contains("tool_limit_exceeded", output.GetProperty("toolCalls")[2].GetProperty("result").GetString());
        Assert.Equal(2, rig.Registry.Connector.Invocations.Count);

        var body = JsonDocument.Parse(rig.Stub.Requests[1].Body).RootElement.GetProperty("messages");
        var answered = wire == Wire.Anthropic
            ? body.EnumerateArray().Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
                .SelectMany(m => m.GetProperty("content").EnumerateArray()).Count(b => b.GetProperty("type").GetString() == "tool_result")
            : body.EnumerateArray().Count(m => m.GetProperty("role").GetString() == "tool");
        Assert.Equal(3, answered);
    }

    /// <summary>
    /// The tenant's per-response maximum lowers the version's per-response cap: version caps (4, 10), tenant maximum (2, 10), three calls in one
    /// response gives 2 dispatched and 1 refused as tool_limit_exceeded. Fails if the executor ignored the tenant per-response maximum.
    /// </summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task TenantPerResponseMaximum_LowersTheVersionPerResponseCap(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.ThreeCallsInOneResponse);

        var result = await RunAsync(rig, new AgentToolCallLimits(4, 10), tenantMaximum: (2, 10));

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var output = OutputOf(result);
        Assert.Equal(1, output.GetProperty("refusedToolCalls").GetInt32());
        Assert.Contains("tool_limit_exceeded", output.GetProperty("toolCalls")[2].GetProperty("result").GetString());
        Assert.Equal(2, rig.Registry.Connector.Invocations.Count);
    }

    /// <summary>
    /// End to end through AgentInvokeNodeExecutor (security review, build-library-console): the tenant per-response maximum (2) is BELOW
    /// the version's cap (4), and the over-cap response starts with a refused call (a tool that is not pinned). min(4, 2) = 2 and every
    /// call counts, so the refused call uses one of the two: exactly ONE call is dispatched and the third is refused as tool_limit_exceeded.
    /// Fails if the executor ignored the tenant maximum (two would be dispatched) or if refused calls did not count (two would be dispatched).
    /// </summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task TenantMaximumBelowVersionCap_AppliesEndToEnd_AndARefusedCallUsesTheCap(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.UnknownThenTwoPinnedInOneResponse);

        var result = await RunAsync(rig, new AgentToolCallLimits(4, 10), tenantMaximum: (2, 10));

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var calls = OutputOf(result).GetProperty("toolCalls");
        Assert.Equal(3, calls.GetArrayLength());
        Assert.Equal("refused", calls[0].GetProperty("outcome").GetString());
        Assert.Contains("tool_not_allowed", calls[0].GetProperty("result").GetString());
        Assert.Equal("succeeded", calls[1].GetProperty("outcome").GetString());
        Assert.Equal("refused", calls[2].GetProperty("outcome").GetString());
        Assert.Contains("tool_limit_exceeded", calls[2].GetProperty("result").GetString());
        Assert.Single(rig.Registry.Connector.Invocations);
    }

    /// <summary>
    /// A provider that repeats a tool call id within one response does not fail the node: the first call runs, the repeat is refused as
    /// a recorded duplicate_id outcome and never dispatched, and the next request carries two tool results with different ids.
    /// </summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task DuplicateToolCallId_IsRefusedAsDuplicate_NodeDoesNotFail_WireIdsStayUnique(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.DuplicateIdInOneResponse);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var calls = OutputOf(result).GetProperty("toolCalls");
        Assert.Equal(2, calls.GetArrayLength());
        Assert.Equal("succeeded", calls[0].GetProperty("outcome").GetString());
        Assert.Equal("refused", calls[1].GetProperty("outcome").GetString());
        Assert.Contains("duplicate_id", calls[1].GetProperty("result").GetString());
        Assert.Single(rig.Registry.Connector.Invocations);

        var messages = JsonDocument.Parse(rig.Stub.Requests[1].Body).RootElement.GetProperty("messages");
        var resultIds = wire == Wire.Anthropic
            ? messages.EnumerateArray().Where(m => m.GetProperty("content").ValueKind == JsonValueKind.Array)
                .SelectMany(m => m.GetProperty("content").EnumerateArray()).Where(b => b.GetProperty("type").GetString() == "tool_result")
                .Select(b => b.GetProperty("tool_use_id").GetString()).ToList()
            : messages.EnumerateArray().Where(m => m.GetProperty("role").GetString() == "tool").Select(m => m.GetProperty("tool_call_id").GetString()).ToList();
        Assert.Equal(2, resultIds.Count);
        Assert.Equal(2, resultIds.Distinct().Count());
    }

    /// <summary>
    /// Anthropic only: the same tool_use id reused in a later turn is refused as duplicate_id and renamed to a provider-safe id, so the stub
    /// (which returns 400 for any id outside ^[a-zA-Z0-9_-]+$) lets the run reach its final answer; only the first call dispatches.
    /// </summary>
    [Fact]
    public async Task DuplicateToolCallId_AcrossTurns_Anthropic_NodeDoesNotFail_WireIdsAreSafe()
    {
        await using var rig = await BuildAsync(Wire.Anthropic, Scenario.DuplicateIdAcrossTurns);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var calls = OutputOf(result).GetProperty("toolCalls");
        Assert.Equal(2, calls.GetArrayLength());
        Assert.Equal("succeeded", calls[0].GetProperty("outcome").GetString());
        Assert.Equal("refused", calls[1].GetProperty("outcome").GetString());
        Assert.Contains("duplicate_id", calls[1].GetProperty("result").GetString());
        Assert.Single(rig.Registry.Connector.Invocations);
        Assert.Equal(3, rig.Stub.Requests.Count);
    }

    /// <summary>With no provider key stored, the call is refused before any HTTP request: the stub sees nothing and the node fails with a clear message.</summary>
    [Theory]
    [InlineData(Wire.Anthropic)]
    [InlineData(Wire.OpenAi)]
    public async Task NoKey_StopsTheCall_BeforeAnyRequest(Wire wire)
    {
        await using var rig = await BuildAsync(wire, Scenario.ToolThenAnswer, storeKeys: false);

        var result = await RunAsync(rig);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Contains("model call failed", result.ErrorMessage);
        Assert.Empty(rig.Stub.Requests);
        Assert.Empty(await LedgerAsync(rig.RunId));
    }
}
