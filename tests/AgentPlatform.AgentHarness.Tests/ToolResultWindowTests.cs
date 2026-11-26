// File: ToolResultWindowTests.cs
// build-agent-execution-performance (deliverable 2): the windowing function is pure and deterministic. Proves identical output on repeated application, a
// summarised result keeping the same text on every later iteration, tool_use/tool_result pairing intact (same ids, same message shape), the pinned task,
// Assistant turns, User repair turns and platform refusals left untouched, window 0 = unchanged, short results kept, no values in the summary line, and
// that through the real AgentHarnessService the recorded tool calls keep their full results while the prompt carries the summary. Real harness, assembler
// and parser; scripted model.

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentHarness.Infrastructure.Compaction;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using AgentPlatform.AgentHarness.Tests.Fakes;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests of <see cref="ToolResultWindow"/>.</summary>
public class ToolResultWindowTests
{
    private static string Big(int n, char c = 'x') => new(c, n);

    /// <summary>Builds a context: pinned task, then for each (tool, result) an assistant call turn and a tool result turn.</summary>
    private static AgentContext Context(params (string Tool, string Result, bool Ok)[] steps)
    {
        var context = new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid())
            .WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "the task", isPinned: true));
        for (var i = 0; i < steps.Length; i++)
        {
            var id = $"c{i + 1}";
            context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.Assistant, $"thinking {i + 1}", toolCalls: new[] { new ParsedToolCall(id, steps[i].Tool, "{}") }));
            context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.ToolResult, null, toolCallOutcomes: new[] { new ToolCallOutcome(id, steps[i].Ok, steps[i].Result) }));
        }

        return context;
    }

    private static string[] Results(AgentContext c) => c.Turns.Where(t => t.Role == AgentTurnRole.ToolResult).SelectMany(t => t.ToolCallOutcomes).Select(o => o.ResultJson).ToArray();

    /// <summary>The newest N results stay in full; older long ones become one line; older short ones stay.</summary>
    [Fact]
    public void Apply_KeepsNewestN_SummarisesOlderLongOnes_AndKeepsShortOnes()
    {
        var context = Context(("get_text", Big(5000), true), ("click", "{\"ok\":true}", true), ("get_text", Big(6000), true), ("get_text", Big(7000), true), ("get_text", Big(8000), true));

        var windowed = ToolResultWindow.Apply(context, 2);

        var r = Results(windowed);
        Assert.StartsWith("[result omitted to save context] tool=get_text outcome=succeeded size=5000 chars.", r[0]);
        Assert.Equal("{\"ok\":true}", r[1]);
        Assert.StartsWith("[result omitted to save context] tool=get_text outcome=succeeded size=6000 chars.", r[2]);
        Assert.Equal(Big(7000), r[3]);
        Assert.Equal(Big(8000), r[4]);
        Assert.EndsWith("Call the tool again if you need it.", r[0]);
    }

    /// <summary>The same turns and settings give byte-identical output; the input context is never changed.</summary>
    [Fact]
    public void Apply_IsDeterministic_AndNeverChangesTheInput()
    {
        var context = Context(("get_text", Big(5000), true), ("extract_table", Big(9000, 'y'), true), ("get_text", Big(7000), true), ("click", "{}", true), ("get_text", Big(8000), true));
        var before = Results(context);

        var a = Results(ToolResultWindow.Apply(context, 3));
        var b = Results(ToolResultWindow.Apply(context, 3));

        Assert.Equal(a, b);
        Assert.Equal(before, Results(context));
    }

    /// <summary>Once an outcome is summarised, every later iteration (more turns appended) gives the same text for it: a stable prefix.</summary>
    [Fact]
    public void Apply_SummarisedText_IsStableAsTheConversationGrows()
    {
        var steps = new List<(string, string, bool)> { ("get_text", Big(5000), true), ("get_text", Big(6000), true), ("get_text", Big(7000), true), ("get_text", Big(8000), true) };
        var first = Results(ToolResultWindow.Apply(Context(steps.ToArray()), 3))[0];
        Assert.StartsWith("[result omitted", first);

        for (var more = 1; more <= 4; more++)
        {
            steps.Add(("extract_table", Big(9000), true));
            var windowed = Results(ToolResultWindow.Apply(Context(steps.ToArray()), 3));
            Assert.Equal(first, windowed[0]);
            Assert.StartsWith("[result omitted", windowed[1]);
        }
    }

    /// <summary>Window 0 (or less) returns the very same context: windowing off.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Apply_WindowZero_ReturnsTheSameContext(int window)
    {
        var context = Context(("get_text", Big(5000), true), ("get_text", Big(6000), true));

        Assert.Same(context, ToolResultWindow.Apply(context, window));
    }

    /// <summary>Tool call ids, their order and pairing with the assistant calls are unchanged; the pinned task, assistant turns and user turns are untouched.</summary>
    [Fact]
    public void Apply_KeepsPairingTaskAssistantAndUserTurnsIntact()
    {
        var context = Context(("get_text", Big(5000), true), ("get_text", Big(6000), true), ("get_text", Big(7000), true))
            .WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "You must finish by calling submit_result."));

        var windowed = ToolResultWindow.Apply(context, 1);

        Assert.Equal(context.Turns.Count, windowed.Turns.Count);
        for (var i = 0; i < context.Turns.Count; i++)
        {
            var o = context.Turns[i];
            var w = windowed.Turns[i];
            Assert.Equal(o.Role, w.Role);
            Assert.Equal(o.TextContent, w.TextContent);
            Assert.Equal(o.IsPinned, w.IsPinned);
            Assert.Equal(o.TurnId, w.TurnId);
            Assert.Equal(o.ToolCalls, w.ToolCalls);
            Assert.Equal(o.ToolCallOutcomes.Select(x => (x.ToolCallId, x.Succeeded)), w.ToolCallOutcomes.Select(x => (x.ToolCallId, x.Succeeded)));
        }

        // Through the real assembler the typed messages keep the same roles, ids and flags; only the text of the old results differs.
        var assembler = new CacheFriendlyPromptAssembler();
        var original = assembler.Assemble(context, "sys", Array.Empty<string>()).Messages!;
        var summarised = assembler.Assemble(windowed, "sys", Array.Empty<string>()).Messages!;
        Assert.Equal(original.Select(m => (m.Role, m.ToolCallId, m.IsToolError)), summarised.Select(m => (m.Role, m.ToolCallId, m.IsToolError)));
        Assert.Equal(Big(7000), summarised.Last(m => m.Role == PromptMessageRole.Tool).Content);
        Assert.Equal("the task", summarised[1].Content);
    }

    /// <summary>Platform refusals and submit-tool rejections are never altered, however old or long; the summary of a failed ordinary result says failed.</summary>
    [Fact]
    public void Apply_NeverAltersRefusalsOrRejections_AndLabelsFailures()
    {
        var refusal = "{\"error\":\"tool_not_allowed\",\"message\":\"" + Big(900) + "\"}";
        var rejection = "{\"error\":\"invalid_result\",\"errors\":[\"" + Big(900) + "\"]}";
        var context = Context(("nope", refusal, false), ("submit_result", rejection, false), ("get_text", "{\"error\":\"timeout\",\"detail\":\"" + Big(900) + "\"}", false), ("get_text", Big(700), true), ("get_text", Big(700), true));

        var r = Results(ToolResultWindow.Apply(context, 2));

        Assert.Equal(refusal, r[0]);
        Assert.Equal(rejection, r[1]);
        Assert.Contains("outcome=failed", r[2]);
        Assert.StartsWith("[result omitted", r[2]);
    }

    /// <summary>The summary holds counts only: rows from a rowCount or a rows array, never a result value.</summary>
    [Fact]
    public void Summarize_CarriesSizeAndRowCount_NeverValues()
    {
        var secretish = "SENSITIVE-CELL-VALUE";
        var table = "{\"rowCount\":42,\"rows\":[{\"a\":\"" + secretish + "\"}],\"pad\":\"" + Big(800) + "\"}";
        var rowsOnly = "{\"rows\":[{\"a\":\"" + secretish + "\"},{\"a\":1}],\"pad\":\"" + Big(800) + "\"}";
        var context = Context(("extract_table", table, true), ("extract_table", rowsOnly, true), ("click", "{}", true));

        var r = Results(ToolResultWindow.Apply(context, 1));

        Assert.Contains(" rows=42.", r[0]);
        Assert.Contains(" rows=2.", r[1]);
        Assert.DoesNotContain(secretish, string.Join("\n", r));
    }

    /// <summary>Through the real AgentHarnessService: the model's prompt carries the summary for old results, while the recorded tool calls keep every full result; window 0 sends everything.</summary>
    [Fact]
    public async Task Harness_SendsSummaries_ButRecordsFullResults()
    {
        var withWindow = await RunAsync(window: 2);
        var without = await RunAsync(window: 0);

        Assert.All(withWindow.Result.ToolCalls!, c => Assert.Equal(c.ToolName == "get_text" ? 9000 : 11, c.ResultJson.Length));
        var lastPrompt = withWindow.Llm.ReceivedRequests.Last().Messages!.Where(m => m.Role == PromptMessageRole.Tool).Select(m => m.Content).ToArray();
        Assert.StartsWith("[result omitted", lastPrompt[0]);
        Assert.Equal(9000, lastPrompt[^2].Length);
        var plain = without.Llm.ReceivedRequests.Last().Messages!.Where(m => m.Role == PromptMessageRole.Tool).Select(m => m.Content).ToArray();
        Assert.All(plain, p => Assert.DoesNotContain("[result omitted", p));
        Assert.Equal(HarnessOutcome.FinalAnswer, withWindow.Result.Outcome);
    }

    private sealed class Binding : IToolBinding
    {
        public IReadOnlyCollection<string> AllowedToolNames { get; } = new[] { "get_text", "click" };

        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct) =>
            Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, request.ToolName == "get_text" ? new string('z', 9000) : "{\"ok\":true}", ToolInvocationErrorKind.None));
    }

    private sealed class PassThroughCompactor : IContextCompactor
    {
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    private static async Task<(HarnessResult Result, ScriptedLlmClient Llm)> RunAsync(int window)
    {
        var names = new[] { "get_text", "click", "get_text", "get_text", "click" };
        var script = names.Select((n, i) => new LlmResponse(null, $"[{{\"id\":\"c{i + 1}\",\"name\":\"{n}\",\"argumentsJson\":\"{{}}\"}}]", new TokenUsage(1, 1), false)).ToList();
        script.Add(new LlmResponse("done", null, new TokenUsage(1, 1), false));
        var llm = new ScriptedLlmClient(script);
        var harness = new AgentHarnessService(
            new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm, new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
            Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 20 }), new NullTestLogger<AgentHarnessService>());
        var request = new HarnessRequest(
            Guid.NewGuid(), "n", Guid.NewGuid(), "sys", "task", new[] { "{\"name\":\"get_text\"}" }, TokenBudget.Create(1_000_000, 1000),
            new HarnessAgentOptions(new Binding(), null, 20, ToolResultWindow: window));
        var result = await harness.RunTurnAsync(request, CancellationToken.None);
        return (result, llm);
    }
}
