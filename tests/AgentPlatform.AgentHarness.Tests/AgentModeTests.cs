// File: AgentModeTests.cs
// Tests for the Harness's agent mode (HarnessRequest.Agent), used by the agent.invoke node: the per-request
// tool binding is the allow-list and the only dispatch path, the agent's own iteration ceiling and
// context limit apply, the model alias is carried to the LLM request, and a failed LLM call is a failure.
// Also proves a request without Agent options (harness.turn) never touches a binding and still uses the
// injected IToolInvoker, exactly as before. Real harness, assembler, parser and context store throughout.

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.Compaction;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using AgentPlatform.AgentHarness.Tests.Fakes;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Agent-mode behaviour of the Harness loop.</summary>
public class AgentModeTests
{
    /// <summary>A binding that counts dispatches and always succeeds.</summary>
    private sealed class RecordingBinding : IToolBinding
    {
        /// <summary>Creates the binding with its allow-list.</summary>
        /// <param name="allowed">The allowed tool names.</param>
        public RecordingBinding(params string[] allowed) => AllowedToolNames = allowed;

        public IReadOnlyCollection<string> AllowedToolNames { get; }

        public int Calls { get; private set; }

        /// <summary>Counts the call and returns a canned success.</summary>
        /// <param name="request">The call to record.</param>
        /// <param name="ct">Cancellation token (unused).</param>
        /// <returns>A successful result.</returns>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, "{\"bound\":true}", ToolInvocationErrorKind.None));
        }
    }

    /// <summary>A compactor that never changes the context.</summary>
    private sealed class PassThroughCompactor : IContextCompactor
    {
        /// <summary>Returns the context unchanged.</summary>
        /// <param name="context">The context.</param>
        /// <param name="budget">The budget (unused).</param>
        /// <returns>The same context.</returns>
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    /// <summary>A context store that counts saves, delegating to the real in-memory store.</summary>
    private sealed class CountingStore : IContextStore
    {
        private readonly InMemoryContextStore _inner = new();

        /// <summary>How many times SaveAsync was called.</summary>
        public int Saves { get; private set; }

        /// <summary>How many times GetOrCreateAsync was called.</summary>
        public int Gets { get; private set; }

        /// <summary>Counts and delegates.</summary>
        /// <param name="runId">Run id.</param>
        /// <param name="nodeId">Node id.</param>
        /// <param name="tenantId">Tenant id.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The inner store's context.</returns>
        public Task<AgentContext> GetOrCreateAsync(Guid runId, string nodeId, Guid tenantId, CancellationToken ct)
        {
            Gets++;
            return _inner.GetOrCreateAsync(runId, nodeId, tenantId, ct);
        }

        /// <summary>Counts and delegates.</summary>
        /// <param name="context">The context to save.</param>
        /// <param name="ct">Cancellation token.</param>
        /// <returns>The inner task.</returns>
        public Task SaveAsync(AgentContext context, CancellationToken ct)
        {
            Saves++;
            return _inner.SaveAsync(context, ct);
        }
    }

    /// <summary>Builds a one-element scripted tool-call array for a tool name.</summary>
    /// <param name="name">The tool name.</param>
    /// <returns>The normalized JSON payload.</returns>
    private static string Call(string name) => $"[{{\"id\":\"c1\",\"name\":\"{name}\",\"argumentsJson\":\"{{}}\"}}]";

    /// <summary>Builds a harness with real parser/assembler and the given fakes.</summary>
    /// <param name="llm">The scripted model.</param>
    /// <param name="invoker">The harness.turn tool invoker.</param>
    /// <param name="store">An optional context store; a fresh in-memory one by default.</param>
    /// <returns>The harness.</returns>
    private static AgentHarnessService Harness(ScriptedLlmClient llm, FakeToolInvoker invoker, IContextStore? store = null) => new(
        store ?? new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
        new NormalizedJsonToolCallParser(), invoker,
        Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 10 }), new NullTestLogger<AgentHarnessService>());

    /// <summary>Builds a request offering one tool schema.</summary>
    /// <param name="agent">Agent options, or null for harness.turn behaviour.</param>
    /// <param name="maxContext">The context token limit.</param>
    /// <param name="schemas">The offered tool schemas; one by default.</param>
    /// <returns>The request.</returns>
    private static HarnessRequest Request(HarnessAgentOptions? agent, int maxContext = 100_000, string[]? schemas = null) => new(
        Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.", schemas ?? new[] { "{\"name\":\"lookup\"}" },
        TokenBudget.Create(maxContext, 1000), agent);

    /// <summary>Builds a run of tool-call responses whose call ids are all different (the Harness refuses a reused id), standing in for a never-ending model.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="callsPerResponse">How many calls each response carries.</param>
    /// <param name="responses">How many responses to script.</param>
    /// <returns>The scripted responses.</returns>
    private static List<LlmResponse> UniqueIdResponses(string name, int callsPerResponse, int responses) =>
        Enumerable.Range(0, responses).Select(r => new LlmResponse(
            null,
            "[" + string.Join(",", Enumerable.Range(0, callsPerResponse).Select(i => $"{{\"id\":\"r{r}c{i}\",\"name\":\"{name}\",\"argumentsJson\":\"{{}}\"}}")) + "]",
            new TokenUsage(5, 5),
            false)).ToList();

    /// <summary>Builds a payload of many calls to one tool.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="count">How many calls.</param>
    /// <returns>The normalized JSON payload.</returns>
    private static string ManyCalls(string name, int count) =>
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":\"c{i}\",\"name\":\"{name}\",\"argumentsJson\":\"{{}}\"}}")) + "]";

    /// <summary>A tool outside the allow-list is refused before dispatch: neither the binding nor the injected invoker is called, and the refusal reaches the model as a tool result.</summary>
    [Fact]
    public async Task ToolOutsideAllowList_IsRefused_AndNothingIsDispatched()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, Call("rm_rf"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var invoker = new FakeToolInvoker();
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, invoker).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(0, binding.Calls);
        Assert.Equal(0, invoker.CallCount);
        var record = Assert.Single(result.ToolCalls!);
        Assert.True(record.Refused);
        Assert.Contains("tool_not_allowed", record.ResultJson);
        Assert.Contains("tool_not_allowed", llm.ReceivedRequests[1].PromptText);
    }

    /// <summary>An allowed tool goes through the binding, not the injected invoker; the agent's own iteration ceiling and model alias apply.</summary>
    [Fact]
    public async Task AllowedTool_UsesBinding_AgentCeilingAndAliasApply()
    {
        var llm = new ScriptedLlmClient(UniqueIdResponses("lookup", 1, 10));
        var invoker = new FakeToolInvoker();
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, invoker).RunTurnAsync(Request(new HarnessAgentOptions(binding, "reasoning", 3)), default);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(3, result.IterationsUsed);
        Assert.Equal(3, binding.Calls);
        Assert.Equal(0, invoker.CallCount);
        Assert.All(llm.ReceivedRequests, r => Assert.Equal("reasoning", r.ModelAlias));
    }

    /// <summary>A prompt that cannot fit the agent's context limit ends the run before any model call.</summary>
    [Fact]
    public async Task PromptOverContextLimit_ReturnsContextLimitExceeded_WithoutCallingTheModel()
    {
        var llm = ScriptedLlmClient.Repeating(new LlmResponse("hi", null, new TokenUsage(1, 1), false));
        var request = Request(new HarnessAgentOptions(new RecordingBinding(), null, 5), maxContext: 1500) with
        {
            SystemInstructions = new string('x', 8000)
        };

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(request, default);

        Assert.Equal(HarnessOutcome.ContextLimitExceeded, result.Outcome);
        Assert.Equal(0, llm.CallCount);
    }

    /// <summary>In agent mode a failed LLM call is a failure, not an empty final answer.</summary>
    [Fact]
    public async Task FailedLlmCall_InAgentMode_IsLlmCallFailed()
    {
        var llm = ScriptedLlmClient.Repeating(new LlmResponse(null, null, new TokenUsage(0, 0), false, "no provider"));

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(new RecordingBinding(), null, 5)), default);

        Assert.Equal(HarnessOutcome.LlmCallFailed, result.Outcome);
        Assert.Equal("no provider", result.ErrorMessage);
    }

    /// <summary>Without Agent options (harness.turn) the injected invoker is used and no tool records or model alias appear: behaviour is unchanged.</summary>
    [Fact]
    public async Task WithoutAgentOptions_BehavesAsBefore()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, Call("lookup"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var invoker = new FakeToolInvoker();

        var result = await Harness(llm, invoker).RunTurnAsync(Request(null), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(1, invoker.CallCount);
        Assert.Null(result.ToolCalls);
        Assert.All(llm.ReceivedRequests, r => Assert.Null(r.ModelAlias));
    }

    /// <summary>The parser tolerates a call with a missing name or arguments: a nameless call becomes an unknown tool (refused), never a null reference.</summary>
    [Fact]
    public void Parser_DefaultsMissingFields()
    {
        var parsed = new NormalizedJsonToolCallParser().Parse(new LlmResponse(null, "[{\"id\":null}]", new TokenUsage(1, 1), false));

        var call = Assert.Single(parsed.ToolCalls);
        Assert.Equal(string.Empty, call.ToolName);
        Assert.Equal("{}", call.ArgumentsJson);
        Assert.False(string.IsNullOrEmpty(call.ToolCallId));
    }

    /// <summary>harness.turn with no tool schemas offered: a provider response carrying tool calls is a final answer (assistant text) and never reaches the invoker.</summary>
    [Fact]
    public async Task HarnessTurn_NoSchemasOffered_ToolCallsNeverReachInvoker()
    {
        var llm = ScriptedLlmClient.Repeating(new LlmResponse("plain answer", Call("anything"), new TokenUsage(5, 5), false));
        var invoker = new FakeToolInvoker();

        var result = await Harness(llm, invoker).RunTurnAsync(Request(null, schemas: Array.Empty<string>()), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal("plain answer", result.FinalAnswerText);
        Assert.Equal(0, invoker.CallCount);
        Assert.Equal(1, llm.CallCount);
    }

    /// <summary>More allowed calls than the per-response cap: only the cap reaches the binding; the rest are refused as tool_limit_exceeded and recorded.</summary>
    [Fact]
    public async Task ManyCallsInOneResponse_AreCappedPerResponse()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, ManyCalls("lookup", 20), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5, 8, 32)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(8, binding.Calls);
        Assert.Equal(20, result.ToolCalls!.Count);
        var limited = result.ToolCalls.Where(c => c.Refused).ToList();
        Assert.Equal(12, limited.Count);
        Assert.All(limited, c => Assert.Contains("tool_limit_exceeded", c.ResultJson));
    }

    /// <summary>Across several responses the per-run cap bounds total dispatches.</summary>
    [Fact]
    public async Task ManyCallsAcrossResponses_AreCappedPerRun()
    {
        var llm = new ScriptedLlmClient(UniqueIdResponses("lookup", 5, 10));
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 4, 8, 12)), default);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(12, binding.Calls);
        Assert.Equal(8, result.ToolCalls!.Count(c => c.Refused));
    }

    /// <summary>Agent mode never writes to or reads from the context store; harness.turn still saves.</summary>
    [Fact]
    public async Task AgentMode_SkipsContextStoreSave_HarnessTurnStillSaves()
    {
        var agentStore = new CountingStore();
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, Call("lookup"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        await Harness(llm, new FakeToolInvoker(), agentStore).RunTurnAsync(Request(new HarnessAgentOptions(new RecordingBinding("lookup"), null, 5)), default);
        Assert.Equal(0, agentStore.Saves);
        Assert.Equal(0, agentStore.Gets);

        var turnStore = new CountingStore();
        var llm2 = ScriptedLlmClient.Repeating(new LlmResponse("hi", null, new TokenUsage(1, 1), false));
        await Harness(llm2, new FakeToolInvoker(), turnStore).RunTurnAsync(Request(null), default);
        Assert.Equal(1, turnStore.Saves);
    }

    /// <summary>Builds a payload with one call per given id, all to the same tool.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="ids">The ids to use, in order (may repeat).</param>
    /// <returns>The normalized JSON payload.</returns>
    private static string CallsWithIds(string name, params string[] ids) =>
        "[" + string.Join(",", ids.Select(id => $"{{\"id\":\"{id}\",\"name\":\"{name}\",\"argumentsJson\":\"{{}}\"}}")) + "]";

    /// <summary>The ids of the tool-role messages in a request, in order.</summary>
    /// <param name="request">The request the model received.</param>
    /// <returns>The tool call ids of the tool messages.</returns>
    private static string[] ToolResultIds(LlmRequest request) =>
        request.Messages!.Where(m => m.Role == PromptMessageRole.Tool).Select(m => m.ToolCallId!).ToArray();

    /// <summary>
    /// A model-supplied id repeated within one response: the first call runs, the repeat is refused as a recorded malformed outcome with
    /// reason duplicate_id and never dispatched, the node does not fail, and the next request carries two tool results with DIFFERENT ids.
    /// </summary>
    [Fact]
    public async Task DuplicateIdWithinOneResponse_IsRefusedAsDuplicateId_AndConversationKeepsUniqueIds()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, CallsWithIds("lookup", "dup", "dup"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(1, binding.Calls);
        Assert.Equal(2, result.ToolCalls!.Count);
        Assert.False(result.ToolCalls[0].Refused);
        Assert.True(result.ToolCalls[1].Refused);
        Assert.Contains("tool_call_malformed", result.ToolCalls[1].ResultJson);
        Assert.Contains("duplicate_id", result.ToolCalls[1].ResultJson);
        var ids = ToolResultIds(llm.ReceivedRequests[1]);
        Assert.Equal(2, ids.Length);
        Assert.Equal(2, ids.Distinct().Count());
    }

    /// <summary>An id reused from an earlier turn of the same node is refused as duplicate_id, never dispatched, and the run continues to a final answer.</summary>
    [Fact]
    public async Task IdReusedFromAnEarlierTurn_IsRefusedAsDuplicateId_AndTheNodeDoesNotFail()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, CallsWithIds("lookup", "same"), new TokenUsage(5, 5), false),
            new LlmResponse(null, CallsWithIds("lookup", "same"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(1, binding.Calls);
        Assert.Contains("duplicate_id", result.ToolCalls![1].ResultJson);
        var ids = ToolResultIds(llm.ReceivedRequests[2]);
        Assert.Equal(2, ids.Length);
        Assert.Equal(2, ids.Distinct().Count());
    }

    /// <summary>
    /// Every id the harness records or sends back is provider-safe (1 to 40 of letters, digits, underscore, hyphen), covering a repeat in one
    /// response, a filled call-1 repeated across turns, a model id equal to a generated form, and unsafe ids (a tilde, 60 characters).
    /// </summary>
    [Fact]
    public async Task EveryIdProduced_IsProviderSafe_AndUnique()
    {
        var long60 = new string('x', 60);
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, CallsWithIds("lookup", "a", "a", "dup_1_1", "dup_1_1"), new TokenUsage(5, 5), false),
            new LlmResponse(null, CallsWithIds("lookup", "call-1"), new TokenUsage(5, 5), false),
            new LlmResponse(null, CallsWithIds("lookup", "call-1", "bad~id", long60), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        var recorded = result.ToolCalls!.Select(t => t.ToolCallId).ToArray();
        Assert.Equal(recorded.Length, recorded.Distinct().Count());
        Assert.All(recorded, id => Assert.Matches("^[a-zA-Z0-9_-]{1,40}$", id));
        foreach (var request in llm.ReceivedRequests.Skip(1))
        {
            var resultIds = ToolResultIds(request);
            Assert.Equal(resultIds.Length, resultIds.Distinct().Count());
            Assert.All(resultIds, id => Assert.Matches("^[a-zA-Z0-9_-]{1,40}$", id));
            var callIds = request.Messages!.Where(m => m.ToolCalls is not null).SelectMany(m => m.ToolCalls!).Select(c => c.ToolCallId).ToArray();
            Assert.All(callIds, id => Assert.Matches("^[a-zA-Z0-9_-]{1,40}$", id));
        }

        // Unsafe ids are a silent rename: the call still dispatches. Dispatched: a, call-1, bad~id (renamed), long (renamed) = 4.
        // Refused: the repeated a (it takes platform id dup_1_1), the model's dup_1_1 (collides with that platform id), the second
        // dup_1_1, and the repeated call-1 = 4.
        Assert.Equal(4, binding.Calls);
        Assert.Equal(4, result.ToolCalls!.Count(t => !t.Refused));
        Assert.Equal(4, result.ToolCalls!.Count(t => t.Refused));
        Assert.Contains(result.ToolCalls!, t => !t.Refused && t.ToolCallId.StartsWith("tc_", StringComparison.Ordinal));
    }

    /// <summary>
    /// An unsafe model id reused in a later turn: turn 1 dispatches it under a platform tc_ id, turn 2 refuses the raw repeat as
    /// duplicate_id (never dispatched), and every id sent or recorded stays provider-safe and unique.
    /// </summary>
    [Fact]
    public async Task UnsafeIdReusedInALaterTurn_IsRefusedAsDuplicateId()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            new LlmResponse(null, CallsWithIds("lookup", "bad~id"), new TokenUsage(5, 5), false),
            new LlmResponse(null, CallsWithIds("lookup", "bad~id"), new TokenUsage(5, 5), false),
            new LlmResponse("done", null, new TokenUsage(5, 5), false)
        });
        var binding = new RecordingBinding("lookup");

        var result = await Harness(llm, new FakeToolInvoker()).RunTurnAsync(Request(new HarnessAgentOptions(binding, null, 5)), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(1, binding.Calls);
        Assert.Equal(2, result.ToolCalls!.Count);
        Assert.False(result.ToolCalls[0].Refused);
        Assert.StartsWith("tc_", result.ToolCalls[0].ToolCallId, StringComparison.Ordinal);
        Assert.True(result.ToolCalls[1].Refused);
        Assert.Contains("duplicate_id", result.ToolCalls[1].ResultJson);
        var recorded = result.ToolCalls.Select(t => t.ToolCallId).ToArray();
        Assert.Equal(2, recorded.Distinct().Count());
        Assert.All(recorded, id => Assert.Matches("^[a-zA-Z0-9_-]{1,40}$", id));
        var ids = ToolResultIds(llm.ReceivedRequests[2]);
        Assert.Equal(2, ids.Distinct().Count());
        Assert.All(ids, id => Assert.Matches("^[a-zA-Z0-9_-]{1,40}$", id));
    }
}
