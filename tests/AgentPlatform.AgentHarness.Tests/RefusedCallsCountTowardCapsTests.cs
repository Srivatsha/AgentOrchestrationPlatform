// File: RefusedCallsCountTowardCapsTests.cs
// Proof of the owner decision of 2026-11-13 (build-library-console): in an agent run every tool call the model
// makes - well-formed, malformed, not on the allow-list, or refused by the binding - uses one call from BOTH the
// per-response cap and the per-node cap, so a model cannot loop on refused calls while real calls stay available.
// These tests drive the REAL harness loop (real parser, assembler and context store) with a scripted model and a
// counting binding; the cap trips at the cap, whatever kind of call crosses it. Normal calls behave as before.

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using AgentPlatform.AgentHarness.Tests.Fakes;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Malformed, unknown and refused tool calls consume the per-response and per-node caps.</summary>
public class RefusedCallsCountTowardCapsTests
{
    /// <summary>A binding that counts dispatches, always succeeds, and allows only the names it was given.</summary>
    private sealed class CountingBinding : IToolBinding
    {
        private readonly ToolInvocationErrorKind _kind;

        /// <summary>Creates the binding.</summary>
        /// <param name="kind">The error kind every dispatched call returns (None for success).</param>
        /// <param name="allowed">The allowed tool names.</param>
        public CountingBinding(ToolInvocationErrorKind kind, params string[] allowed)
        {
            _kind = kind;
            AllowedToolNames = allowed;
        }

        public IReadOnlyCollection<string> AllowedToolNames { get; }

        /// <summary>How many calls reached the binding.</summary>
        public int Calls { get; private set; }

        /// <summary>Counts the call and returns the configured outcome.</summary>
        /// <param name="request">The call.</param>
        /// <param name="ct">Cancellation (unused).</param>
        /// <returns>A success, or a result carrying the configured error kind.</returns>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, _kind == ToolInvocationErrorKind.None, "{\"bound\":true}", _kind));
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

    /// <summary>One scripted call: a name, and whether the provider adapter flagged it malformed.</summary>
    /// <param name="Name">The tool name.</param>
    /// <param name="Malformed">True to flag the call malformed.</param>
    private sealed record Call(string Name, bool Malformed = false);

    /// <summary>Builds a model response carrying the calls, with ids unique across the whole script (the Harness refuses a reused id).</summary>
    /// <param name="response">The response index, used to make ids unique.</param>
    /// <param name="calls">The calls in this response.</param>
    /// <returns>The scripted response.</returns>
    private static LlmResponse Response(int response, params Call[] calls) => new(
        null,
        "[" + string.Join(",", calls.Select((c, i) =>
            $"{{\"id\":\"r{response}c{i}\",\"name\":\"{c.Name}\",\"argumentsJson\":\"{{}}\"" + (c.Malformed ? ",\"malformed\":\"arguments_not_object\"" : string.Empty) + "}")) + "]",
        new TokenUsage(5, 5),
        false);

    /// <summary>A final-answer response.</summary>
    private static LlmResponse Done() => new("done", null, new TokenUsage(5, 5), false);

    /// <summary>Builds the real harness over the scripted model.</summary>
    /// <param name="llm">The scripted model.</param>
    /// <returns>The harness.</returns>
    private static AgentHarnessService Harness(ScriptedLlmClient llm) => new(
        new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
        new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
        Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 50 }), new NullTestLogger<AgentHarnessService>());

    /// <summary>Builds an agent request with the given caps and iteration ceiling.</summary>
    /// <param name="binding">The binding.</param>
    /// <param name="perResponse">The per-response cap.</param>
    /// <param name="perNode">The per-node cap.</param>
    /// <param name="iterations">The iteration ceiling.</param>
    /// <returns>The request.</returns>
    private static HarnessRequest Request(IToolBinding binding, int perResponse, int perNode, int iterations = 20) => new(
        Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.", new[] { "{\"name\":\"lookup\"}" },
        TokenBudget.Create(100_000, 1000), new HarnessAgentOptions(binding, null, iterations, perResponse, perNode));

    /// <summary>Counts recorded calls whose result carries a marker.</summary>
    private static int Count(HarnessResult result, string marker) => result.ToolCalls!.Count(c => c.ResultJson.Contains(marker, StringComparison.Ordinal));

    /// <summary>Malformed calls use the per-response cap: the first N are malformed refusals, the rest are limit refusals, nothing is dispatched.</summary>
    [Fact]
    public async Task MalformedCalls_ConsumeThePerResponseCap()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            Response(0, Enumerable.Repeat(0, 5).Select(_ => new Call("lookup", Malformed: true)).ToArray()),
            Done()
        });
        var binding = new CountingBinding(ToolInvocationErrorKind.None, "lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, perResponse: 3, perNode: 100), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(0, binding.Calls);
        Assert.Equal(5, result.ToolCalls!.Count);
        Assert.All(result.ToolCalls, c => Assert.True(c.Refused));
        Assert.Equal(3, Count(result, "tool_call_malformed"));
        Assert.Equal(2, Count(result, "tool_limit_exceeded"));
    }

    /// <summary>Unknown-tool calls use the per-response cap, so a valid call after them in the same response is refused as over the cap.</summary>
    [Fact]
    public async Task UnknownToolCalls_ConsumeThePerResponseCap_SoALaterValidCallIsRefused()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            Response(0, new Call("rm_rf"), new Call("drop_all"), new Call("lookup"), new Call("lookup")),
            Done()
        });
        var binding = new CountingBinding(ToolInvocationErrorKind.None, "lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, perResponse: 3, perNode: 100), default);

        Assert.Equal(2, Count(result, "tool_not_allowed"));
        Assert.Equal(1, binding.Calls);
        Assert.Equal(1, Count(result, "tool_limit_exceeded"));
        var last = result.ToolCalls![^1];
        Assert.True(last.Refused);
        Assert.Contains("tool_limit_exceeded", last.ResultJson);
    }

    /// <summary>Refused calls use the per-node cap across responses: once refusals have used it up, a real call is refused as over the node cap and never reaches the binding.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Per-node cap 5, per-response cap 8. Three responses of two unknown calls each use 6 calls (5 refused as unknown, then one over the cap).
    /// 2. A fourth response carries a valid call: it is refused as over the node (run) cap and the binding is never called.
    /// </remarks>
    [Fact]
    public async Task RefusedCalls_ConsumeThePerNodeCap_AcrossResponses()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            Response(0, new Call("nope"), new Call("nope")),
            Response(1, new Call("nope"), new Call("nope")),
            Response(2, new Call("nope"), new Call("nope")),
            Response(3, new Call("lookup")),
            Done()
        });
        var binding = new CountingBinding(ToolInvocationErrorKind.None, "lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, perResponse: 8, perNode: 5), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(0, binding.Calls);
        Assert.Equal(7, result.ToolCalls!.Count);
        Assert.Equal(5, Count(result, "tool_not_allowed"));
        Assert.Equal(2, Count(result, "tool_limit_exceeded"));
        Assert.Contains("\"run\"", result.ToolCalls[^1].ResultJson);
        Assert.True(result.ToolCalls[^1].Refused);
    }

    /// <summary>Calls the binding itself refuses were dispatched, so they use the caps like any other call.</summary>
    [Fact]
    public async Task CallsRefusedByTheBinding_ConsumeTheCaps()
    {
        var llm = new ScriptedLlmClient(new[]
        {
            Response(0, new Call("lookup"), new Call("lookup"), new Call("lookup")),
            Done()
        });
        var binding = new CountingBinding(ToolInvocationErrorKind.Refused, "lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, perResponse: 2, perNode: 100), default);

        Assert.Equal(2, binding.Calls);
        Assert.Equal(3, result.ToolCalls!.Count(c => c.Refused));
        Assert.Equal(1, Count(result, "tool_limit_exceeded"));
    }

    /// <summary>A model that only ever emits refused calls reaches the cap and every later call is a limit refusal, instead of unknown or malformed refusals continuing for all of MaxIterations.</summary>
    [Fact]
    public async Task ARunawayModelOfRefusedCalls_HitsTheNodeCap_WhileTheIterationCeilingStillEndsTheLoop()
    {
        var script = Enumerable.Range(0, 12).Select(i => Response(i, new Call("nope", Malformed: i % 2 == 0))).ToArray();
        var llm = new ScriptedLlmClient(script);
        var binding = new CountingBinding(ToolInvocationErrorKind.None, "lookup");

        var result = await Harness(llm).RunTurnAsync(Request(binding, perResponse: 8, perNode: 4, iterations: 12), default);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(0, binding.Calls);
        Assert.Equal(12, result.ToolCalls!.Count);
        Assert.Equal(4, result.ToolCalls.Count(c => !c.ResultJson.Contains("tool_limit_exceeded", StringComparison.Ordinal)));
        Assert.Equal(8, Count(result, "tool_limit_exceeded"));
    }

    /// <summary>Well-formed allowed calls behave exactly as before: the first N dispatch and call N+1 is refused over the cap, per response and per node.</summary>
    [Fact]
    public async Task NormalCalls_AreCappedAsBefore_PerResponseAndPerNode()
    {
        var perResponse = new CountingBinding(ToolInvocationErrorKind.None, "lookup");
        var llmA = new ScriptedLlmClient(new[] { Response(0, Enumerable.Repeat(0, 6).Select(_ => new Call("lookup")).ToArray()), Done() });
        var a = await Harness(llmA).RunTurnAsync(Request(perResponse, perResponse: 4, perNode: 100), default);
        Assert.Equal(4, perResponse.Calls);
        Assert.Equal(2, Count(a, "tool_limit_exceeded"));

        var perNode = new CountingBinding(ToolInvocationErrorKind.None, "lookup");
        var llmB = new ScriptedLlmClient(new[]
        {
            Response(0, new Call("lookup"), new Call("lookup")), Response(1, new Call("lookup"), new Call("lookup")), Response(2, new Call("lookup"), new Call("lookup")), Done()
        });
        var b = await Harness(llmB).RunTurnAsync(Request(perNode, perResponse: 8, perNode: 5), default);
        Assert.Equal(5, perNode.Calls);
        Assert.Equal(1, Count(b, "tool_limit_exceeded"));
        Assert.Equal(HarnessOutcome.FinalAnswer, b.Outcome);
    }
}
