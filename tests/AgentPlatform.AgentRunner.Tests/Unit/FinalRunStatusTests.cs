// File: FinalRunStatusTests.cs
// The mapping from a run's output to the final status the Runner records. It must agree with what
// the Gateway reads from the engine (DurableTaskWorkflowRunDispatcher.MapStatus): Cancelled output
// is Cancelled, any other normal end is Completed, whatever the Succeeded flag says.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using Xunit;

/// <summary>Tests of <see cref="WorkflowOrchestration.FinalStatusOf"/>.</summary>
public sealed class FinalRunStatusTests
{
    /// <summary>A cancelled output (an operator cancel or a rejected approval) is Cancelled.</summary>
    [Fact]
    public void CancelledOutput_IsCancelled() =>
        Assert.Equal(RecordedRunStatus.Cancelled, WorkflowOrchestration.FinalStatusOf(new WorkflowRunOutput("n", false, null, null, Cancelled: true)));

    /// <summary>A normal end is Completed whether the path succeeded or not; the output carries the difference.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NormalEnd_IsCompleted(bool succeeded) =>
        Assert.Equal(RecordedRunStatus.Completed, WorkflowOrchestration.FinalStatusOf(new WorkflowRunOutput("n", succeeded, null, null)));
}
