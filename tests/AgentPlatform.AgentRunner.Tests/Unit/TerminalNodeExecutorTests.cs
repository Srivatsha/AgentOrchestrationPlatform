// File: TerminalNodeExecutorTests.cs
// Unit tests for the real TerminalNodeExecutor - covers both of the sample workflow's terminal
// nodes ("Completed" and "Rejected" - platform-flow-atlas.html §02), which share this one
// executor, distinguished purely by each node's own Properties["Outcome"] configuration.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using Xunit;

/// <summary>Exercises the real <see cref="TerminalNodeExecutor"/> directly, independent of DTF.</summary>
public sealed class TerminalNodeExecutorTests
{
    private readonly TerminalNodeExecutor _sut = new();

    /// <summary>Builds a <see cref="NodeContext"/> for a terminal node with the given configured properties (e.g. <c>Outcome</c>) and prior output to carry forward.</summary>
    /// <param name="properties">This terminal node's own configured properties.</param>
    /// <param name="previousOutput">The preceding node's structured output, which a terminal node carries forward verbatim.</param>
    /// <returns>A <see cref="NodeContext"/> ready to pass to <see cref="TerminalNodeExecutor.ExecuteAsync"/>.</returns>
    private static NodeContext BuildContext(IReadOnlyDictionary<string, string> properties, string? previousOutput) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "Terminal",
        NodeType: TerminalNodeExecutor.NodeType,
        Properties: properties,
        NodeVisitCount: 1,
        PreviousOutputPayloadJson: previousOutput,
        ExternalEventPayloadJson: null);

    /// <summary>The default (no "Outcome" property) terminal reports Succeeded - the sample workflow's "Completed" terminal.</summary>
    [Fact]
    public async Task ExecuteAsync_DefaultConfiguration_ReportsSucceeded()
    {
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: "{\"decision\":\"Approved\"}");

        var result = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("{\"decision\":\"Approved\"}", result.OutputPayloadJson);
    }

    /// <summary>An "Outcome"="Failed"-configured terminal reports Failed with no error category - the sample workflow's "Rejected" terminal, a normal business outcome, never a system error.</summary>
    [Fact]
    public async Task ExecuteAsync_FailedOutcomeConfiguration_ReportsFailedWithNoErrorCategory()
    {
        var context = BuildContext(new Dictionary<string, string> { ["Outcome"] = "Failed" }, previousOutput: "{\"decision\":\"Rejected\"}");

        var result = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Null(result.ErrorCategory);
        Assert.Equal(NodeOutcome.Failed, result.GetRoutingOutcome());
    }

    /// <summary>A Failed end ALWAYS declares its failure (owner fix B): queueDeclared plus queueFailure with the default BUSINESS_FAILED, so the queue consumer can tell a deliberate Failed end from a broken step. A Succeeded end with nothing declared still carries the previous output.</summary>
    [Fact]
    public async Task ExecuteAsync_FailedOutcome_AlwaysDeclaresTheBusinessFailure()
    {
        var failed = await _sut.ExecuteAsync(BuildContext(new Dictionary<string, string> { ["Outcome"] = "Failed" }, previousOutput: "{\"decision\":\"Rejected\"}"), CancellationToken.None);
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"BUSINESS_FAILED\"}}", failed.OutputPayloadJson);

        var named = await _sut.ExecuteAsync(BuildContext(new Dictionary<string, string> { ["Outcome"] = "Failed", ["ReasonCode"] = "NO_PO" }, previousOutput: "{}"), CancellationToken.None);
        Assert.Equal("{\"queueDeclared\":true,\"queueFailure\":{\"reasonCode\":\"NO_PO\"}}", named.OutputPayloadJson);

        var ok = await _sut.ExecuteAsync(BuildContext(new Dictionary<string, string>(), previousOutput: "{\"x\":1}"), CancellationToken.None);
        Assert.Equal("{\"x\":1}", ok.OutputPayloadJson);
    }

    /// <summary>Re-running the same terminal node produces the identical result - trivially, unconditionally idempotent, since it performs no side effect of its own.</summary>
    [Fact]
    public async Task ExecuteAsync_RunTwice_IsIdempotent()
    {
        var context = BuildContext(new Dictionary<string, string>(), previousOutput: "{\"x\":1}");

        var first = await _sut.ExecuteAsync(context, CancellationToken.None);
        var second = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.OutputPayloadJson, second.OutputPayloadJson);
    }
}
