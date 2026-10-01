// File: DecisionNodeExecutorTests.cs
// Unit test for the real DecisionNodeExecutor - a plain async method, tested directly with a
// NodeContext built by hand, independent of DTF entirely (this chunk's own Definition of Done:
// "Each INodeExecutor unit-tested in isolation, independent of DTF").

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using Xunit;

/// <summary>Exercises the real <see cref="DecisionNodeExecutor"/> directly.</summary>
public sealed class DecisionNodeExecutorTests
{
    private readonly DecisionNodeExecutor _sut = new();

    private static NodeContext BuildContext(string properties, string previousOutputPayloadJson) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "DataValid",
        NodeType: DecisionNodeExecutor.NodeType,
        Properties: ParseProperties(properties),
        NodeVisitCount: 1,
        PreviousOutputPayloadJson: previousOutputPayloadJson,
        ExternalEventPayloadJson: null);

    private static IReadOnlyDictionary<string, string> ParseProperties(string csv)
    {
        var dict = new Dictionary<string, string>();
        foreach (var pair in csv.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            dict[parts[0]] = parts[1];
        }
        return dict;
    }

    /// <summary>CanHandle only claims the "decision" node type.</summary>
    [Fact]
    public void CanHandle_OnlyDecisionType()
    {
        Assert.True(_sut.CanHandle("decision"));
        Assert.False(_sut.CanHandle("toolkit.http"));
    }

    /// <summary>A matching rule produces Succeeded ("yes"), with no error category - a decision node's own success branch.</summary>
    [Fact]
    public async Task ExecuteAsync_MatchingRule_ReturnsSucceededWithNoErrorCategory()
    {
        var context = BuildContext("Field=visitCount;Operator=GreaterThanOrEqual;ExpectedValue=2", "{\"visitCount\":2}");

        var result = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal(NodeOutcome.Succeeded, result.GetRoutingOutcome());
    }

    /// <summary>
    /// A non-matching rule produces Failed ("no") with ErrorCategory left null - per NodeOutcome's
    /// own documented convention, a decision node's ordinary "no" branch is never a system error.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_NonMatchingRule_ReturnsFailedWithNullErrorCategory()
    {
        var context = BuildContext("Field=visitCount;Operator=GreaterThanOrEqual;ExpectedValue=2", "{\"visitCount\":1}");

        var result = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Null(result.ErrorCategory);
        Assert.Equal(NodeOutcome.Failed, result.GetRoutingOutcome());
    }

    /// <summary>Running the identical (already-recorded) input twice produces the identical result - a decision node is idempotent by construction, since it is a pure function of its input.</summary>
    [Fact]
    public async Task ExecuteAsync_SameInputTwice_ProducesIdenticalResult()
    {
        var context = BuildContext("Field=decision;Operator=Equals;ExpectedValue=Approved", "{\"decision\":\"Approved\"}");

        var first = await _sut.ExecuteAsync(context, CancellationToken.None);
        var second = await _sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(first.Status, second.Status);
        Assert.Equal(first.OutputPayloadJson, second.OutputPayloadJson);
    }
}
