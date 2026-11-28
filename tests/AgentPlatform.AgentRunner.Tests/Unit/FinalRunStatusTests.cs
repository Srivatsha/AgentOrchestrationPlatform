// File: FinalRunStatusTests.cs
// The mapping from a run's output to the final status the Runner records. It must agree with what
// the Gateway reads from the engine (DurableTaskWorkflowRunDispatcher.MapStatus): Cancelled output
// is Cancelled, an output that names a failed step (build-run-failure-status) is Failed, any other normal end is Completed,
// whatever the Succeeded flag says.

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

    /// <summary>An output that names a failed step is Failed.</summary>
    [Fact]
    public void FailedStepOutput_IsFailed() =>
        Assert.Equal(RecordedRunStatus.Failed, WorkflowOrchestration.FinalStatusOf(new WorkflowRunOutput("n", false, "x", null, FailedNodeId: "n", FailedNodeName: "N", FailureReason: "x", FailureCategory: "ToolFailure")));

    /// <summary>Cancelled always beats Failed, even if an output somehow carries both.</summary>
    [Fact]
    public void CancelledAndFailed_IsCancelled() =>
        Assert.Equal(RecordedRunStatus.Cancelled, WorkflowOrchestration.FinalStatusOf(new WorkflowRunOutput("n", false, "x", null, Cancelled: true, FailedNodeId: "n")));

    /// <summary>An output recorded before the failure fields existed (they deserialize as null) still reads as it did.</summary>
    [Fact]
    public void OldStoredOutput_WithoutTheNewFields_StillDeserializes()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<WorkflowRunOutput>("{\"FinalNodeId\":\"n\",\"Succeeded\":false,\"OutputSummary\":\"x\",\"OutputPayloadJson\":null,\"Cancelled\":false,\"CancelReason\":null}")!;
        Assert.Null(old.FailedNodeId);
        Assert.Equal(RecordedRunStatus.Completed, WorkflowOrchestration.FinalStatusOf(old));
    }

    /// <summary>A real failure has an error category; a decision's "no" and a terminal's Failed outcome do not.</summary>
    [Fact]
    public void GenuineFailure_NeedsAnErrorCategory()
    {
        Assert.True(WorkflowOrchestration.IsGenuineFailure(NodeResult.Failed("n", AgentPlatform.AgentRunner.Domain.Enums.NodeErrorCategory.ToolFailure, "boom")));
        Assert.False(WorkflowOrchestration.IsGenuineFailure(new NodeResult("n", NodeExecutionStatus.Failed, null, "no", null, null, null)));
        Assert.False(WorkflowOrchestration.IsGenuineFailure(NodeResult.Succeeded("n", null, null)));
    }

    /// <summary>A normal end is Completed whether the path succeeded or not; the output carries the difference.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NormalEnd_IsCompleted(bool succeeded) =>
        Assert.Equal(RecordedRunStatus.Completed, WorkflowOrchestration.FinalStatusOf(new WorkflowRunOutput("n", succeeded, null, null)));
}
