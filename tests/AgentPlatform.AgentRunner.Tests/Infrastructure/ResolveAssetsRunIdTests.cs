// File: ResolveAssetsRunIdTests.cs
// build-platform-audit QA-14: ResolveAssetsActivity.RunIdOf derives the run id recorded on runner.asset.secret-bound rows from the DTF instance id.
// A top-level run's instance id is its run id; a sub-workflow's is "<run>:w1...", whose prefix is the top-level run; anything that is not a GUID
// (or no instance id at all) gives null, so a row never carries a made-up run id.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using Xunit;

/// <summary>Pure tests of <see cref="ResolveAssetsActivity.RunIdOf"/>.</summary>
public sealed class ResolveAssetsRunIdTests
{
    /// <summary>A top-level instance id and a sub-workflow instance id both give the top-level run's GUID.</summary>
    [Fact]
    public void RunIdOf_TopLevelAndSubWorkflowInstanceIds_GiveTheRunGuid()
    {
        var runId = Guid.NewGuid();

        Assert.Equal(runId, ResolveAssetsActivity.RunIdOf(runId.ToString()));
        Assert.Equal(runId, ResolveAssetsActivity.RunIdOf($"{runId}:w1"));
        Assert.Equal(runId, ResolveAssetsActivity.RunIdOf($"{runId}:w1:w2"));
    }

    /// <summary>A non-GUID instance id, an empty one and null give null.</summary>
    /// <param name="instanceId">The instance id.</param>
    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("not-a-guid:w1")]
    [InlineData("")]
    [InlineData(null)]
    public void RunIdOf_NonGuidOrMissing_GivesNull(string? instanceId)
    {
        Assert.Null(ResolveAssetsActivity.RunIdOf(instanceId));
    }
}
