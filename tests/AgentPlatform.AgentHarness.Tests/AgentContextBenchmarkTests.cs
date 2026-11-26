// File: AgentContextBenchmarkTests.cs
// build-agent-execution-performance benchmark (part of the definition of done). Replays a Web Navigator-style transcript through the REAL AgentHarnessService
// with a scripted fake model: 12 iterations and 15 tool calls, including 3 get_text on body (about 30,000 characters each), 2 extract_table results (about
// 8,000 characters each) and small click/navigate results. It records the characters and estimated tokens (characters / 4) that would be sent to the model
// on each iteration and in total, with windowing off (window 0, "before") and the default window of 3 ("after"), prints the numbers, and asserts after is at
// most half of before. Wall time cannot be measured with a fake provider (the owner verifies on the demo lab).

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
using Xunit.Abstractions;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>The before/after context-size benchmark of tool-result windowing.</summary>
public class AgentContextBenchmarkTests
{
    private readonly ITestOutputHelper _output;

    /// <summary>Creates the test with xUnit's output sink.</summary>
    /// <param name="output">Where the numbers are printed.</param>
    public AgentContextBenchmarkTests(ITestOutputHelper output) => _output = output;

    /// <summary>The 15 calls in order, split across 11 tool-calling iterations (iteration 12 answers).</summary>
    private static readonly string[][] Iterations =
    {
        new[] { "navigate_to_url" },
        new[] { "click" },
        new[] { "get_text" },                 // body, ~30,000 chars
        new[] { "extract_table" },            // ~8,000 chars
        new[] { "click" },
        new[] { "get_text" },                 // body
        new[] { "extract_table" },            // ~8,000 chars
        new[] { "click" },
        new[] { "get_text", "click" },        // body
        new[] { "navigate_to_url", "click" },
        new[] { "click", "navigate_to_url", "click" },
    };

    private sealed class WebBinding : IToolBinding
    {
        public IReadOnlyCollection<string> AllowedToolNames { get; } = new[] { "navigate_to_url", "click", "get_text", "extract_table" };

        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            var json = request.ToolName switch
            {
                "get_text" => "{\"text\":\"" + new string('t', 30_000) + "\"}",
                "extract_table" => "{\"rowCount\":40,\"rows\":[" + string.Join(",", Enumerable.Range(0, 40).Select(i => "{\"invoice\":\"INV-" + i + "\",\"note\":\"" + new string('n', 170) + "\"}")) + "]}",
                _ => "{\"ok\":true}",
            };
            return Task.FromResult(new ToolInvocationResult(request.ToolCallId, true, json, ToolInvocationErrorKind.None));
        }
    }

    private sealed class PassThroughCompactor : IContextCompactor
    {
        public Task<AgentContext> CompactAsync(AgentContext context, TokenBudget budget) => Task.FromResult(context);
    }

    private static async Task<(long[] PerIteration, HarnessResult Result)> ReplayAsync(int window)
    {
        var script = new List<LlmResponse>();
        var n = 0;
        foreach (var iteration in Iterations)
        {
            var calls = string.Join(",", iteration.Select(name => $"{{\"id\":\"call_{++n}\",\"name\":\"{name}\",\"argumentsJson\":\"{{\\\"target\\\":{{\\\"strictSelector\\\":\\\"body\\\"}}}}\"}}"));
            script.Add(new LlmResponse(null, "[" + calls + "]", new TokenUsage(1, 1), false));
        }

        script.Add(new LlmResponse("All invoices read.", null, new TokenUsage(1, 1), false));
        var llm = new ScriptedLlmClient(script);
        var harness = new AgentHarnessService(
            new InMemoryContextStore(), new PassThroughCompactor(), new CacheFriendlyPromptAssembler(), llm, new NormalizedJsonToolCallParser(), new FakeToolInvoker(),
            Options.Create(new AgentHarnessOptions { MaxToolCallIterations = 20 }), new NullTestLogger<AgentHarnessService>());
        var request = new HarnessRequest(
            Guid.NewGuid(), "web", Guid.NewGuid(), "You are a web navigator agent. Read the portal and report the invoices.", "Read all invoice pages.",
            new[] { "{\"name\":\"get_text\",\"description\":\"Read text\"}" }, TokenBudget.Create(2_000_000, 1000),
            new HarnessAgentOptions(new WebBinding(), null, 12, ToolResultWindow: window));

        var result = await harness.RunTurnAsync(request, CancellationToken.None);
        var perIteration = llm.ReceivedRequests
            .Select(r => r.Messages!.Sum(m => (long)m.Content.Length + (m.ToolCalls?.Sum(c => (long)c.ToolName.Length + c.ArgumentsJson.Length) ?? 0)))
            .ToArray();
        return (perIteration, result);
    }

    /// <summary>The default window cuts the characters sent to the model to at most half of sending everything.</summary>
    [Fact]
    public async Task DefaultWindow_SendsAtMostHalfOfTheCharactersOfNoWindow()
    {
        var (before, beforeResult) = await ReplayAsync(0);
        var (after, afterResult) = await ReplayAsync(3);

        Assert.Equal(12, before.Length);
        Assert.Equal(12, after.Length);
        Assert.Equal(15, beforeResult.ToolCalls!.Count);
        Assert.Equal(3, beforeResult.ToolCalls!.Count(c => c.ToolName == "get_text" && c.ResultJson.Length > 29_000));
        Assert.Equal(2, beforeResult.ToolCalls!.Count(c => c.ToolName == "extract_table" && c.ResultJson.Length is > 7_000 and < 9_500));
        // The Run page keeps full results either way.
        Assert.Equal(beforeResult.ToolCalls!.Select(c => c.ResultJson.Length), afterResult.ToolCalls!.Select(c => c.ResultJson.Length));

        var beforeTotal = before.Sum();
        var afterTotal = after.Sum();
        _output.WriteLine("iteration | chars before | chars after | est tokens before | est tokens after");
        for (var i = 0; i < before.Length; i++)
        {
            _output.WriteLine($"{i + 1,9} | {before[i],12} | {after[i],11} | {before[i] / 4,17} | {after[i] / 4,16}");
        }

        _output.WriteLine($"    total | {beforeTotal,12} | {afterTotal,11} | {beforeTotal / 4,17} | {afterTotal / 4,16}  (after is {100.0 * afterTotal / beforeTotal:F1}% of before)");

        Assert.True(afterTotal * 2 <= beforeTotal, $"after {afterTotal} must be at most half of before {beforeTotal}");
    }
}
