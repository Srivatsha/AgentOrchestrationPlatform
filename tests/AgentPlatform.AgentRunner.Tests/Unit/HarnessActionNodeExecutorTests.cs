// File: HarnessActionNodeExecutorTests.cs
// Unit tests for the real HarnessActionNodeExecutor, isolated from DTF and from the real Agent
// Harness/LLM Gateway pipeline via a fake IAgentHarness - the real composed pipeline (real
// AgentHarnessService + real LlmGateway + FakeLlmProviderClient) is exercised for real,
// separately, in Infrastructure/HarnessActionNodeExecutorRealIntegrationTests.cs and in the big
// replay test. This test's own focus is this executor's OWN logic: the TaskInput fallback to the
// preceding node's output (what lets "Fix / Transform" operate on "Validate"'s output) and the
// NodeVisitCount loop-back signal carried into the structured output payload.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;

using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Exercises the real <see cref="HarnessActionNodeExecutor"/> against a fake <see cref="IAgentHarness"/>.</summary>
public sealed class HarnessActionNodeExecutorTests
{
    /// <summary>A minimal fake standing in only for the real, composed Agent Harness/LLM Gateway pipeline.</summary>
    private sealed class FakeAgentHarness : IAgentHarness
    {
        public HarnessRequest? LastRequest { get; private set; }
        public HarnessResult ResultToReturn { get; set; } = new(HarnessOutcome.FinalAnswer, "ok", new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 1);

        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult(ResultToReturn);
        }
    }

    /// <summary>Builds a <see cref="NodeContext"/> for a "Validate"/"Fix Transform"-style harness node with the given configuration/prior-output/visit-count combination.</summary>
    /// <param name="properties">This node's own configured properties (e.g. <c>TaskInput</c>, <c>SystemInstructions</c>).</param>
    /// <param name="previousOutput">The preceding node's structured output, or null.</param>
    /// <param name="visitCount">This node's own visit count for this run, as the orchestrator would compute it.</param>
    /// <returns>A <see cref="NodeContext"/> ready to pass to <see cref="HarnessActionNodeExecutor.ExecuteAsync"/>.</returns>
    private static NodeContext BuildContext(IReadOnlyDictionary<string, string> properties, string? previousOutput, int visitCount) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "Validate",
        NodeType: HarnessActionNodeExecutor.NodeType,
        Properties: properties,
        NodeVisitCount: visitCount,
        PreviousOutputPayloadJson: previousOutput,
        ExternalEventPayloadJson: null);

    /// <summary>When the node's own Properties declare no TaskInput, it falls back to the preceding node's output - the mechanism that lets "Fix / Transform" operate on "Validate"'s output.</summary>
    [Fact]
    public async Task ExecuteAsync_NoConfiguredTaskInput_FallsBackToPreviousOutput()
    {
        var fakeHarness = new FakeAgentHarness();
        var sut = new HarnessActionNodeExecutor(fakeHarness, NullLogger<HarnessActionNodeExecutor>.Instance);
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: "{\"prior\":true}", visitCount: 2);

        await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("{\"prior\":true}", fakeHarness.LastRequest!.TaskInput);
    }

    /// <summary>A configured TaskInput property wins over the preceding node's output.</summary>
    [Fact]
    public async Task ExecuteAsync_ConfiguredTaskInput_TakesPrecedence()
    {
        var fakeHarness = new FakeAgentHarness();
        var sut = new HarnessActionNodeExecutor(fakeHarness, NullLogger<HarnessActionNodeExecutor>.Instance);
        var context = BuildContext(new Dictionary<string, string> { ["TaskInput"] = "explicit" }, previousOutput: "{\"prior\":true}", visitCount: 1);

        await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("explicit", fakeHarness.LastRequest!.TaskInput);
    }

    /// <summary>A FinalAnswer outcome carries NodeContext.NodeVisitCount forward in the structured output - the "Data valid?" decision node's own loop-back signal.</summary>
    [Fact]
    public async Task ExecuteAsync_FinalAnswer_CarriesVisitCountForward()
    {
        var fakeHarness = new FakeAgentHarness
        {
            ResultToReturn = new HarnessResult(HarnessOutcome.FinalAnswer, "done", new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 3)
        };
        var sut = new HarnessActionNodeExecutor(fakeHarness, NullLogger<HarnessActionNodeExecutor>.Instance);
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: null, visitCount: 2);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var doc = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal(2, doc.RootElement.GetProperty("visitCount").GetInt32());
        Assert.Equal(3, doc.RootElement.GetProperty("iterationsUsed").GetInt32());
    }

    /// <summary>LlmBudgetExceeded is a graceful, categorized (Transient) failure, never an uncaught exception.</summary>
    [Fact]
    public async Task ExecuteAsync_LlmBudgetExceeded_ReturnsTransientFailure()
    {
        var fakeHarness = new FakeAgentHarness
        {
            ResultToReturn = new HarnessResult(HarnessOutcome.LlmBudgetExceeded, null, new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 1)
        };
        var sut = new HarnessActionNodeExecutor(fakeHarness, NullLogger<HarnessActionNodeExecutor>.Instance);
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: null, visitCount: 1);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Transient, result.ErrorCategory);
    }

    /// <summary>MaxIterationsExceeded is a graceful, categorized (non-retryable Validation) failure, never an uncaught exception.</summary>
    [Fact]
    public async Task ExecuteAsync_MaxIterationsExceeded_ReturnsValidationFailure()
    {
        var fakeHarness = new FakeAgentHarness
        {
            ResultToReturn = new HarnessResult(HarnessOutcome.MaxIterationsExceeded, null, new AgentContext(Guid.NewGuid(), "n", Guid.NewGuid()), 10)
        };
        var sut = new HarnessActionNodeExecutor(fakeHarness, NullLogger<HarnessActionNodeExecutor>.Instance);
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: null, visitCount: 1);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("iteration ceiling", result.ErrorMessage);
    }
}
