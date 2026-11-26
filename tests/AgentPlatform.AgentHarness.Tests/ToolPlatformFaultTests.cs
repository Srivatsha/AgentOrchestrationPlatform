// File: ToolPlatformFaultTests.cs
// Revision cycle 2 of build-browser-connection-wizard: a tool that reports a PLATFORM FAULT (no browser could be started: low memory, launch failure, lost session) ends the agent
// loop at once with HarnessOutcome.ToolPlatformFault. These tests drive the REAL harness loop (real parser, assembler and context store) with a scripted model and a fake binding:
//   * the tool call is recorded (failed, not refused, with the tool's own error JSON), the model is NOT called again and the error is never handed back to it;
//   * the remaining calls of the same response do not run;
//   * an ordinary page-level failure (TargetRejected, for example element not found) still reaches the model, which can then finish normally.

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

/// <summary>A tool platform fault stops the agent loop; a page-level failure does not.</summary>
public class ToolPlatformFaultTests
{
    private const string LowMemoryJson = "{\"error\":\"BROWSER_LOW_MEMORY\",\"category\":\"PlatformFault\",\"message\":\"The Runner does not have enough free memory to start a browser.\"}";

    /// <summary>A binding that returns one fixed result for every dispatched call and counts the dispatches.</summary>
    private sealed class FixedBinding : IToolBinding
    {
        private readonly ToolInvocationResult _template;

        /// <summary>Creates the binding.</summary>
        /// <param name="kind">The error kind returned.</param>
        /// <param name="json">The result JSON returned.</param>
        public FixedBinding(ToolInvocationErrorKind kind, string json) => _template = new ToolInvocationResult(string.Empty, kind == ToolInvocationErrorKind.None, json, kind);

        /// <inheritdoc/>
        public IReadOnlyCollection<string> AllowedToolNames { get; } = new[] { "open_browser" };

        /// <summary>How many calls reached the binding.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_template with { ToolCallId = request.ToolCallId });
        }
    }

    /// <summary>A compactor that never changes the context.</summary>
    private sealed class PassThroughCompactor : IContextCompactor
    {
        /// <inheritdoc/>
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    /// <summary>A model response asking for <paramref name="count"/> open_browser calls.</summary>
    private static LlmResponse Calls(int response, int count) => new(
        null,
        "[" + string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":\"r{response}c{i}\",\"name\":\"open_browser\",\"argumentsJson\":\"{{}}\"}}")) + "]",
        new TokenUsage(5, 5),
        false);

    /// <summary>A final-answer response.</summary>
    private static LlmResponse Done() => new("done", null, new TokenUsage(5, 5), false);

    /// <summary>Builds the real harness over the scripted model.</summary>
    private static AgentHarnessService Harness(ScriptedLlmClient llm) => new(
        new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
        new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
        Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 50 }), new NullTestLogger<AgentHarnessService>());

    /// <summary>Builds an agent request over the binding.</summary>
    private static HarnessRequest Request(IToolBinding binding) => new(
        Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.", new[] { "{\"name\":\"open_browser\"}" },
        TokenBudget.Create(100_000, 1000), new HarnessAgentOptions(binding, null, 20, 8, 100));

    /// <summary>A platform fault ends the loop: the call is recorded failed with its code, the model is called once only, and a later call of the same response never runs.</summary>
    [Fact]
    public async Task PlatformFault_StopsTheLoop_ModelNotCalledAgain_ErrorNotHandedBack()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, 2), Done() });
        var binding = new FixedBinding(ToolInvocationErrorKind.PlatformFault, LowMemoryJson);

        var result = await Harness(llm).RunTurnAsync(Request(binding), default);

        Assert.Equal(HarnessOutcome.ToolPlatformFault, result.Outcome);
        Assert.Equal(1, llm.CallCount);
        Assert.Equal(1, binding.Calls);
        var record = Assert.Single(result.ToolCalls!);
        Assert.False(record.Succeeded);
        Assert.False(record.Refused);
        Assert.Contains("BROWSER_LOW_MEMORY", record.ResultJson, StringComparison.Ordinal);
        Assert.Equal(LowMemoryJson, result.ErrorMessage);
        Assert.DoesNotContain(result.FinalContext.Turns, t => t.ToolCallOutcomes is { Count: > 0 });
    }

    /// <summary>
    /// build-project-connections D4: a LINK REFUSAL (the project has no usable link to the tool's connection) stops the loop exactly like a platform fault: the call is recorded as REFUSED (nothing was sent)
    /// with the tool's plain error JSON, the model is called once only, the remaining calls of the response do not run and the error is never handed back to the model.
    /// </summary>
    [Fact]
    public async Task LinkRefused_StopsTheLoop_ModelNotCalledAgain_ErrorNotHandedBack()
    {
        const string json = "{\"error\":\"PROJECT_NOT_LINKED\",\"category\":\"LinkRefused\",\"message\":\"This project cannot use ERP. A project admin can link it on the connection's Projects tab.\"}";
        var llm = new ScriptedLlmClient(new[] { Calls(0, 2), Done() });
        var binding = new FixedBinding(ToolInvocationErrorKind.LinkRefused, json);

        var result = await Harness(llm).RunTurnAsync(Request(binding), default);

        Assert.Equal(HarnessOutcome.ToolPlatformFault, result.Outcome);
        Assert.Equal(1, llm.CallCount);
        Assert.Equal(1, binding.Calls);
        var record = Assert.Single(result.ToolCalls!);
        Assert.False(record.Succeeded);
        Assert.True(record.Refused);
        Assert.Contains("PROJECT_NOT_LINKED", record.ResultJson, StringComparison.Ordinal);
        Assert.Equal(json, result.ErrorMessage);
        Assert.DoesNotContain(result.FinalContext.Turns, t => t.ToolCallOutcomes is { Count: > 0 });
    }

    /// <summary>A binding that succeeds on its first call and reports a platform fault on its second, counting dispatches.</summary>
    private sealed class SucceedThenFaultBinding : IToolBinding
    {
        /// <inheritdoc/>
        public IReadOnlyCollection<string> AllowedToolNames { get; } = new[] { "open_browser" };

        /// <summary>How many calls reached the binding.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Calls == 1
                ? new ToolInvocationResult(request.ToolCallId, true, "{\"ok\":true}", ToolInvocationErrorKind.None)
                : new ToolInvocationResult(request.ToolCallId, false, LowMemoryJson, ToolInvocationErrorKind.PlatformFault));
        }
    }

    /// <summary>A tool invoker (the non-agent path) that reports a platform fault for every call and counts them.</summary>
    private sealed class FaultingInvoker : IToolInvoker
    {
        /// <summary>How many calls reached the invoker.</summary>
        public int Calls { get; private set; }

        /// <inheritdoc/>
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, false, LowMemoryJson, ToolInvocationErrorKind.PlatformFault));
        }
    }

    /// <summary>
    /// A fault in the second of three calls of one response: the first ran and is recorded succeeded, the second is recorded failed, the third never runs, and the transcript holds no tool outcome.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Script one response with three open_browser calls, then a final answer that must never be requested.
    /// 2. Run the real harness over a binding that succeeds once and then faults.
    /// 3. Assert ToolPlatformFault, one model call, two dispatches, two records (succeeded then failed) and no tool outcome in the transcript.
    /// </remarks>
    [Fact]
    public async Task PlatformFault_InTheSecondOfThreeCalls_FirstRan_ThirdDidNot_NothingInTheTranscript()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, 3), Done() });
        var binding = new SucceedThenFaultBinding();

        var result = await Harness(llm).RunTurnAsync(Request(binding), default);

        Assert.Equal(HarnessOutcome.ToolPlatformFault, result.Outcome);
        Assert.Equal(1, llm.CallCount);
        Assert.Equal(2, binding.Calls);
        Assert.Equal(new[] { true, false }, result.ToolCalls!.Select(r => r.Succeeded).ToArray());
        Assert.Contains("BROWSER_LOW_MEMORY", result.ToolCalls![1].ResultJson, StringComparison.Ordinal);
        Assert.DoesNotContain(result.FinalContext.Turns, t => t.ToolCallOutcomes is { Count: > 0 });
    }

    /// <summary>Non-agent mode (Agent is null) keeps its old behaviour: a PlatformFault error kind from the invoker is an ordinary tool result handed to the model, which then finishes.</summary>
    [Fact]
    public async Task NonAgentMode_PlatformFaultKind_IsNotSpecial_TheLoopContinues()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, 1), Done() });
        var invoker = new FaultingInvoker();
        var harness = new AgentHarnessService(
            new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm,
            new NormalizedJsonToolCallParser(), invoker,
            Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 50 }), new NullTestLogger<AgentHarnessService>());
        var request = new HarnessRequest(Guid.NewGuid(), "node-1", Guid.NewGuid(), "You are an agent.", "Do it.", new[] { "{\"name\":\"open_browser\"}" }, TokenBudget.Create(100_000, 1000));

        var result = await harness.RunTurnAsync(request, default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        Assert.Equal(1, invoker.Calls);
        Assert.Null(result.ToolCalls);
        Assert.Contains(result.FinalContext.Turns, t => t.ToolCallOutcomes is { Count: > 0 });
    }

    /// <summary>An ordinary page-level failure (TargetRejected) goes back to the model, which can finish normally: the loop continues.</summary>
    [Fact]
    public async Task PageLevelFailure_StillReachesTheModel_AndTheRunCanComplete()
    {
        var llm = new ScriptedLlmClient(new[] { Calls(0, 1), Done() });
        var binding = new FixedBinding(ToolInvocationErrorKind.TargetRejected, "{\"error\":\"ELEMENT_NOT_FOUND\",\"category\":\"TargetRejected\",\"message\":\"No element matched the target in time.\"}");

        var result = await Harness(llm).RunTurnAsync(Request(binding), default);

        Assert.Equal(HarnessOutcome.FinalAnswer, result.Outcome);
        Assert.Equal(2, llm.CallCount);
        Assert.Contains(result.FinalContext.Turns, t => t.ToolCallOutcomes is { Count: > 0 });
    }
}
