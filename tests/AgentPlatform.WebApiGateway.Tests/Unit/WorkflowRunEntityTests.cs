// File: WorkflowRunEntityTests.cs
// Unit tests for WorkflowRun.ReconcileObservedStatus - the one piece of real Domain logic this
// component's entity carries, run in isolation with no database or DTF client in the loop.

using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Unit tests for <see cref="WorkflowRun"/> - see this file's own header.</summary>
public sealed class WorkflowRunEntityTests
{
    /// <summary>Builds a freshly constructed run in Queued status, with a random tenant and version id.</summary>
    private static WorkflowRun NewQueuedRun() =>
        new(RunId.New(), new TenantId(Guid.NewGuid()), new WorkflowVersionId(Guid.NewGuid()), triggerId: null);

    /// <summary>Verifies observing the same status the run is already in reports no change and touches no timestamp.</summary>
    [Fact]
    public void ReconcileObservedStatus_SameStatus_ReportsNoChange()
    {
        var run = NewQueuedRun();

        var changed = run.ReconcileObservedStatus(RunStatus.Queued, DateTime.UtcNow);

        Assert.False(changed);
        Assert.Equal(RunStatus.Queued, run.Status);
        Assert.Null(run.StartedAt);
    }

    /// <summary>Verifies moving off Queued into Running sets StartedAt but leaves CompletedAt null.</summary>
    [Fact]
    public void ReconcileObservedStatus_TransitionToRunning_SetsStartedAt_NotCompletedAt()
    {
        var run = NewQueuedRun();
        var now = DateTime.UtcNow;

        var changed = run.ReconcileObservedStatus(RunStatus.Running, now);

        Assert.True(changed);
        Assert.Equal(RunStatus.Running, run.Status);
        Assert.Equal(now, run.StartedAt);
        Assert.Null(run.CompletedAt);
    }

    /// <summary>Verifies going straight from Queued to Completed sets both StartedAt and CompletedAt to the same observed timestamp.</summary>
    [Fact]
    public void ReconcileObservedStatus_TransitionToCompleted_SetsBothStartedAndCompletedAt()
    {
        var run = NewQueuedRun();
        var now = DateTime.UtcNow;

        var changed = run.ReconcileObservedStatus(RunStatus.Completed, now);

        Assert.True(changed);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(now, run.StartedAt);
        Assert.Equal(now, run.CompletedAt);
    }

    /// <summary>Verifies a later reconcile call never moves an already-set StartedAt, even as the run continues to Completed.</summary>
    [Fact]
    public void ReconcileObservedStatus_AlreadyStarted_DoesNotOverwriteStartedAt()
    {
        var run = NewQueuedRun();
        var firstObserved = DateTime.UtcNow;
        run.ReconcileObservedStatus(RunStatus.Running, firstObserved);

        var laterObserved = firstObserved.AddMinutes(5);
        var changed = run.ReconcileObservedStatus(RunStatus.Completed, laterObserved);

        Assert.True(changed);
        Assert.Equal(firstObserved, run.StartedAt);
        Assert.Equal(laterObserved, run.CompletedAt);
    }

    /// <summary>Verifies CompletedAt, once set by reaching a terminal status, is never overwritten by a later observation.</summary>
    [Fact]
    public void ReconcileObservedStatus_AlreadyTerminal_DoesNotOverwriteCompletedAt()
    {
        var run = NewQueuedRun();
        var completedAt = DateTime.UtcNow;
        run.ReconcileObservedStatus(RunStatus.Completed, completedAt);

        // Section 22 (C2) terminal guard: once a run is terminal, no later observation - not even a
        // different terminal status, which stands in here for a scripted-dispatcher edge case - may
        // change its status or move CompletedAt.
        var changed = run.ReconcileObservedStatus(RunStatus.Failed, completedAt.AddMinutes(10));

        Assert.False(changed);
        Assert.Equal(RunStatus.Completed, run.Status);
        Assert.Equal(completedAt, run.CompletedAt);
    }

    /// <summary>Verifies constructing a RunId from Guid.Empty throws.</summary>
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void RunId_RejectsEmptyGuid(string emptyGuid)
    {
        Assert.Throws<ArgumentException>(() => new RunId(Guid.Parse(emptyGuid)));
    }

    /// <summary>Verifies TryParse returns false (never throws) for a malformed string, an empty-GUID string, or null.</summary>
    [Fact]
    public void RunId_TryParse_RejectsMalformedOrEmpty()
    {
        Assert.False(RunId.TryParse("not-a-guid", out _));
        Assert.False(RunId.TryParse(Guid.Empty.ToString(), out _));
        Assert.False(RunId.TryParse(null, out _));
    }

    /// <summary>Verifies TryParse accepts a well-formed, non-empty GUID string.</summary>
    [Fact]
    public void RunId_TryParse_AcceptsWellFormedGuid()
    {
        var guid = Guid.NewGuid();
        Assert.True(RunId.TryParse(guid.ToString(), out var runId));
        Assert.Equal(guid, runId.Value);
    }

    /// <summary>Verifies a value outside the three seeded ref.EnvironmentCodes rows is rejected.</summary>
    [Fact]
    public void EnvironmentName_RejectsUnknownValue()
    {
        Assert.Throws<ArgumentException>(() => new EnvironmentName("Sandbox"));
    }

    /// <summary>Verifies each of the three seeded ref.EnvironmentCodes values is accepted.</summary>
    [Theory]
    [InlineData("Dev")]
    [InlineData("Staging")]
    [InlineData("Prod")]
    public void EnvironmentName_AcceptsSeededValues(string value)
    {
        var environment = new EnvironmentName(value);
        Assert.Equal(value, environment.Value);
    }
}
