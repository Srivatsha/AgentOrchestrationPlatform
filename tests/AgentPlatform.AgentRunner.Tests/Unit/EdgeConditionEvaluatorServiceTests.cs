// File: EdgeConditionEvaluatorServiceTests.cs
// Unit tests for the real IEdgeConditionEvaluator implementation this chunk ships -
// EdgeConditionEvaluatorService.cs's own header calls out this exact eligibility rule as the one
// that makes a loop-back edge and an unconditional next-step edge both work; this test proves it
// directly, independent of DTF, per this chunk's own Definition of Done ("Each INodeExecutor
// unit-tested in isolation, independent of DTF, since it's a plain async method" - the same bar
// applied here to the equally DTF-independent IEdgeConditionEvaluator/IGraphInterpreter pair).

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Entities;
using AgentPlatform.AgentRunner.Domain.Enums;

using Xunit;

/// <summary>Exercises the real <see cref="EdgeConditionEvaluatorService"/> against every <see cref="EdgeConditionType"/>/<see cref="NodeOutcome"/> combination.</summary>
public sealed class EdgeConditionEvaluatorServiceTests
{
    private readonly EdgeConditionEvaluatorService _sut = new();

    /// <summary>An <see cref="EdgeConditionType.Always"/> edge is eligible regardless of outcome - this is what makes a loop-back edge (e.g. Fix/Transform -&gt; Validate) unconditionally followable.</summary>
    [Theory]
    [InlineData(NodeOutcome.Succeeded)]
    [InlineData(NodeOutcome.Failed)]
    public void IsEligible_AlwaysEdge_MatchesEveryOutcome(NodeOutcome outcome)
    {
        var edge = new GraphEdge("e1", "A", "B", EdgeConditionType.Always);

        Assert.True(_sut.IsEligible(edge, outcome));
    }

    /// <summary>An <see cref="EdgeConditionType.OnSuccess"/> edge is eligible only after a Succeeded outcome.</summary>
    [Fact]
    public void IsEligible_OnSuccessEdge_MatchesOnlySucceeded()
    {
        var edge = new GraphEdge("e1", "A", "B", EdgeConditionType.OnSuccess);

        Assert.True(_sut.IsEligible(edge, NodeOutcome.Succeeded));
        Assert.False(_sut.IsEligible(edge, NodeOutcome.Failed));
    }

    /// <summary>An <see cref="EdgeConditionType.OnFailure"/> edge is eligible only after a Failed outcome.</summary>
    [Fact]
    public void IsEligible_OnFailureEdge_MatchesOnlyFailed()
    {
        var edge = new GraphEdge("e1", "A", "B", EdgeConditionType.OnFailure);

        Assert.True(_sut.IsEligible(edge, NodeOutcome.Failed));
        Assert.False(_sut.IsEligible(edge, NodeOutcome.Succeeded));
    }
}
