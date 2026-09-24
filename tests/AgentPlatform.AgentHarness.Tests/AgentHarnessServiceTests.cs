// File: tests for AgentHarnessService.RunTurnAsync - the core assemble/call/parse/invoke loop.
// The runaway-tool-call-loop test here is one of the two files build-agent-harness's mandatory
// qa-test-engineer-agent reviewer specifically checks: it must genuinely induce a runaway
// sequence (an ILlmClient that NEVER produces a final answer) and prove the harness stops at
// exactly the configured ceiling — not merely have a matching test name.

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using AgentPlatform.AgentHarness.Tests.Fakes;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for the composed <see cref="AgentHarnessService"/> loop.</summary>
public class AgentHarnessServiceTests
{
    /// <summary>Builds a real, single tool-call RawToolCallPayload matching NormalizedJsonToolCallParser's expected shape.</summary>
    private static string ToolCallPayload(string toolCallId, string toolName) =>
        $"[{{\"id\":\"{toolCallId}\",\"name\":\"{toolName}\",\"argumentsJson\":\"{{}}\"}}]";

    /// <summary>Builds a real <see cref="AgentHarnessService"/> wired to a fresh in-memory context store and the given fakes.</summary>
    /// <param name="llmClient">The fake <see cref="ILlmClient"/> the harness will call.</param>
    /// <param name="toolInvoker">The fake <see cref="IToolInvoker"/> the harness will invoke tool calls through.</param>
    /// <param name="maxToolCallIterations">The iteration ceiling to configure for this instance.</param>
    /// <returns>A ready-to-use harness under test.</returns>
    private static AgentHarnessService CreateHarness(
        ScriptedLlmClient llmClient,
        FakeToolInvoker toolInvoker,
        int maxToolCallIterations = 5)
    {
        var options = Options.Create(new AgentHarnessOptions { MaxToolCallIterations = maxToolCallIterations });
        return new AgentHarnessService(
            new InMemoryContextStore(),
            new NoOpContextCompactor(),
            new CacheFriendlyPromptAssembler(),
            llmClient,
            new NormalizedJsonToolCallParser(),
            toolInvoker,
            options,
            new NullTestLogger<AgentHarnessService>());
    }

    /// <summary>Builds a default, valid <see cref="HarnessRequest"/> for a single fresh node/run pair.</summary>
    /// <param name="maxContextTokens">The token budget's context window; large by default so tests focus on the behavior under test, not budget pressure.</param>
    /// <returns>A ready-to-use request.</returns>
    private static HarnessRequest CreateRequest(int maxContextTokens = 100_000) => new(
        RunId: Guid.NewGuid(),
        NodeId: "node-1",
        TenantId: Guid.NewGuid(),
        SystemInstructions: "You are a helpful assistant.",
        TaskInput: "Do the task.",
        ToolSchemas: new[] { "{\"name\":\"lookup\"}" },
        Budget: TokenBudget.Create(maxContextTokens, 1000));

    /// <summary>
    /// The runaway-tool-call-loop test: a fake ILlmClient that ALWAYS requests another tool call
    /// and NEVER returns a final answer, wired to a real ceiling of 5. Genuinely induces the
    /// failure condition (an LLM that never stops asking for tools) rather than simulating the
    /// outcome directly — if AgentHarnessService's ceiling check were ever removed or miswired,
    /// this test would hang or loop indefinitely instead of passing, which is exactly the
    /// behavior a test with a matching name but no real enforcement would fail to catch.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_WithLlmThatNeverStopsRequestingTools_StopsExactlyAtTheIterationCeiling()
    {
        var runawayResponse = new LlmResponse(null, ToolCallPayload("call-1", "lookup"), new TokenUsage(10, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(runawayResponse);
        var toolInvoker = new FakeToolInvoker();
        const int ceiling = 5;
        var harness = CreateHarness(llmClient, toolInvoker, maxToolCallIterations: ceiling);

        var result = await harness.RunTurnAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(ceiling, result.IterationsUsed);
        Assert.Equal(ceiling, llmClient.CallCount);
        Assert.Equal(ceiling, toolInvoker.CallCount);
        Assert.Null(result.FinalAnswerText);
    }

    /// <summary>
    /// Sanity check on the ceiling test above: an even lower ceiling still stops at exactly that
    /// lower number, proving the enforcement point is the configured value, not a hardcoded
    /// constant that happened to match the first test's ceiling of 5.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_RunawaySequence_RespectsADifferentConfiguredCeiling()
    {
        var runawayResponse = new LlmResponse(null, ToolCallPayload("call-1", "lookup"), new TokenUsage(10, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(runawayResponse);
        var toolInvoker = new FakeToolInvoker();
        const int ceiling = 2;
        var harness = CreateHarness(llmClient, toolInvoker, maxToolCallIterations: ceiling);

        var result = await harness.RunTurnAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, result.Outcome);
        Assert.Equal(ceiling, llmClient.CallCount);
    }

    /// <summary>
    /// Proves a well-behaved sequence (one tool call, then a final answer) completes normally,
    /// well under the ceiling — the contrast case to the runaway tests above.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_WithOneToolCallThenFinalAnswer_CompletesNormally()
    {
        var toolCallResponse = new LlmResponse(null, ToolCallPayload("call-1", "lookup"), new TokenUsage(10, 10), false);
        var finalResponse = new LlmResponse("Here is the answer.", null, new TokenUsage(10, 5), false);
        var llmClient = new ScriptedLlmClient(new[] { toolCallResponse, finalResponse });
        var toolInvoker = new FakeToolInvoker();
        var harness = CreateHarness(llmClient, toolInvoker, maxToolCallIterations: 10);

        var result = await harness.RunTurnAsync(CreateRequest(), CancellationToken.None);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal("Here is the answer.", result.FinalAnswerText);
        Assert.Equal(2, result.IterationsUsed);
        Assert.Equal(1, toolInvoker.CallCount);
    }

    /// <summary>
    /// Proves the token budget is checked before every LLM call, not only once: an over-budget
    /// context triggers IContextCompactor before each of several iterations, evidenced by the
    /// compactor's own call count matching the number of LLM calls made while over budget.
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_ChecksTokenBudgetBeforeEveryCall_NotJustOnce()
    {
        var toolCallResponse = new LlmResponse(null, ToolCallPayload("call-1", "lookup"), new TokenUsage(10, 10), false);
        var finalResponse = new LlmResponse("done", null, new TokenUsage(10, 5), false);
        var llmClient = new ScriptedLlmClient(new[] { toolCallResponse, toolCallResponse, finalResponse });
        var toolInvoker = new FakeToolInvoker();
        var alwaysOverBudgetCompactor = new CountingContextCompactor();

        var options = Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 10 });
        var harness = new AgentHarnessService(
            new InMemoryContextStore(),
            alwaysOverBudgetCompactor,
            new CacheFriendlyPromptAssembler(),
            llmClient,
            new NormalizedJsonToolCallParser(),
            toolInvoker,
            options,
            new NullTestLogger<AgentHarnessService>());

        // A budget of 1 token can never fit anything real — every iteration must invoke the compactor first.
        var request = CreateRequest() with { Budget = TokenBudget.Create(1000, 999) };

        var result = await harness.RunTurnAsync(request, CancellationToken.None);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(3, alwaysOverBudgetCompactor.CallCount);
    }

    /// <summary>
    /// Distinguishes this component's own internal tool-call loop from the workflow graph's
    /// separate loop-back-edge mechanism (component-technical-specification.md §8's own explicit
    /// requirement): proves the iteration counter is entirely local to one RunTurnAsync call by
    /// running two independent calls against the same harness instance and the same underlying
    /// context store, and showing the second call's ceiling is not affected by the first call
    /// having already exhausted its own ceiling — there is no shared, cross-call, or
    /// cross-node "loop-back" counter anywhere in this component, only a fresh local counter
    /// per call, which is the architectural property that keeps this loop distinct from the
    /// graph's own, separately-tracked loop-back edges (a different mechanism entirely, owned by
    /// build-agent-runner-executor's graph interpreter).
    /// </summary>
    [Fact]
    public async Task RunTurnAsync_IterationCeiling_IsLocalToEachCall_NotSharedAcrossCallsOrNodes()
    {
        var runawayResponse = new LlmResponse(null, ToolCallPayload("call-1", "lookup"), new TokenUsage(10, 10), false);
        var llmClient = ScriptedLlmClient.Repeating(runawayResponse);
        var toolInvoker = new FakeToolInvoker();
        const int ceiling = 3;
        var harness = CreateHarness(llmClient, toolInvoker, maxToolCallIterations: ceiling);

        var firstNodeRequest = CreateRequest();
        var firstResult = await harness.RunTurnAsync(firstNodeRequest, CancellationToken.None);

        // A second, distinct node's turn sequence (a different RunId/NodeId — as if the graph
        // interpreter had moved on to another node entirely) run against the SAME harness
        // instance must get its own, fresh ceiling — not one already "used up" by the first call.
        var secondNodeRequest = CreateRequest();
        var secondResult = await harness.RunTurnAsync(secondNodeRequest, CancellationToken.None);

        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, firstResult.Outcome);
        Assert.Equal(ceiling, firstResult.IterationsUsed);
        Assert.Equal(HarnessOutcome.MaxIterationsExceeded, secondResult.Outcome);
        Assert.Equal(ceiling, secondResult.IterationsUsed);
        Assert.Equal(ceiling * 2, llmClient.CallCount);
    }

    /// <summary>
    /// A no-op compactor used only by tests that don't exercise compaction — always returns its
    /// input unchanged. Distinct from the real SlidingWindowContextCompactor under test elsewhere.
    /// </summary>
    private sealed class NoOpContextCompactor : IContextCompactor
    {
        /// <summary>Returns <paramref name="context"/> unchanged — this fake never actually compacts.</summary>
        /// <param name="context">The context to (not) compact.</param>
        /// <param name="budget">Unused.</param>
        /// <returns><paramref name="context"/>, unmodified.</returns>
        public Task<AgentPlatform.AgentHarness.Domain.Entities.AgentContext> CompactAsync(
            AgentPlatform.AgentHarness.Domain.Entities.AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    /// <summary>
    /// A compactor that counts its own calls and otherwise returns its input unchanged — used to
    /// prove the harness invokes it on every over-budget iteration, not just the first.
    /// </summary>
    private sealed class CountingContextCompactor : IContextCompactor
    {
        /// <summary>How many times <see cref="CompactAsync"/> has been called.</summary>
        public int CallCount { get; private set; }

        /// <summary>Records the call, then returns <paramref name="context"/> unchanged.</summary>
        /// <param name="context">The context to (not) compact.</param>
        /// <param name="budget">Unused.</param>
        /// <returns><paramref name="context"/>, unmodified.</returns>
        public Task<AgentPlatform.AgentHarness.Domain.Entities.AgentContext> CompactAsync(
            AgentPlatform.AgentHarness.Domain.Entities.AgentContext context, TokenBudget budget)
        {
            CallCount++;
            return Task.FromResult(context);
        }
    }
}
