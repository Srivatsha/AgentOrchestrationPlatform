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
    private sealed class RecordingBinding : IToolBinding
    {
        public RecordingBinding(params string[] allowed) => AllowedToolNames = allowed;

        public IReadOnlyCollection<string> AllowedToolNames { get; }

        public int Calls { get; private set; }

        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, "{\"bound\":true}", ToolInvocationErrorKind.None));
        }
    }

    private sealed class PassThroughCompactor : IContextCompactor
    {
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    private static string Call(string name) => $"[{{\"id\":\"c1\",\"name\":\"{name}\",\"argumentsJson\":\"{{}}\"}}]";

    private static AgentHarnessService Harness(ScriptedLlmClient llm, FakeToolInvoker invoker) => new(
        new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
        new NormalizedJsonToolCallParser(), invoker,
        Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 10 }), new NullTestLogger<AgentHarnessService>());

    private static HarnessRequest Request(HarnessAgentOptions? agent, int maxContext = 100_000) => new(
        Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.", new[] { "{\"name\":\"lookup\"}" },
        TokenBudget.Create(maxContext, 1000), agent);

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
        var llm = ScriptedLlmClient.Repeating(new LlmResponse(null, Call("lookup"), new TokenUsage(5, 5), false));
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
}
