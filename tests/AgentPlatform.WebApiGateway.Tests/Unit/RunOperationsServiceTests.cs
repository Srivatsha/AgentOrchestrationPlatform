// File: RunOperationsServiceTests.cs
// Unit tests for the real WorkflowRunCanceller (cancel and run-again, component-technical-specification.md
// section 22) and the real ApprovalInbox - each exercised against
// hand-written fakes of the ports it composes (the fakes in Fakes.cs), never a mocking library. (The
// Gateway-to-Approvals hop is now in process; its adapter is covered by InProcessApprovalTaskServiceTests.)

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Cancel, run-again, inbox and Approvals-client unit tests - see this file's own header.</summary>
public sealed class RunOperationsServiceTests
{
    private static readonly UserId Canceller = new(Guid.NewGuid());

    /// <summary>The cancel and rerun service wired over the same fakes the other Gateway tests use, plus a tenant-aware reader.</summary>
    private sealed class Rig
    {
        public FakeWorkflowRunRepository Repository { get; } = new();
        public FakeWorkflowRunDispatcher Dispatcher { get; } = new();
        public FakeRunListStore ListStore { get; } = new();
        public FakeWorkflowRunService RunService { get; } = new() { StartResult = RunId.New() };
        public TenantId Tenant { get; } = new(Guid.NewGuid());
        public WorkflowRunCanceller Service { get; }

        public Rig()
        {
            var reader = new DtfReconcilingWorkflowRunReader(Repository, Dispatcher, ListStore, NullLogger<DtfReconcilingWorkflowRunReader>.Instance);
            Service = new WorkflowRunCanceller(Repository, reader, Dispatcher, ListStore, RunService, NullLogger<WorkflowRunCanceller>.Instance);
        }

        /// <summary>Inserts a run for the rig's tenant whose engine reports <paramref name="engineStatus"/>.</summary>
        public async Task<WorkflowRun> RunAsync(RunStatus engineStatus, string input = "{\"a\":1}")
        {
            var run = new WorkflowRun(RunId.New(), Tenant, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
            await Repository.InsertAsync(run, input);
            Dispatcher.StatusToReturn = (engineStatus, null);
            return run;
        }
    }

    /// <summary>A Queued run with no orchestration instance is cancelled directly, and no signal is raised.</summary>
    [Fact]
    public async Task Cancel_QueuedRunWithNoInstance_IsCancelledDirectly()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Queued);
        rig.Dispatcher.StatusToReturn = (null, null);
        rig.Dispatcher.InstanceExists = false;

        await rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, "no longer needed", CancellationToken.None);

        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.Empty(rig.Dispatcher.CancelRaised);
        Assert.True(rig.Repository.CancellationRequests.ContainsKey(run.RunId.Value));
    }

    /// <summary>The dispatch race: the run moved from Queued to Dispatched between the read and the conditional cancel, so the signal is raised instead.</summary>
    [Fact]
    public async Task Cancel_QueuedRunClaimedByDispatchFirst_FallsBackToTheSignal()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Queued);
        rig.Dispatcher.StatusToReturn = (null, null);
        Assert.True(await rig.Repository.TryClaimForDispatchAsync(run.RunId));

        await rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, null, CancellationToken.None);

        Assert.NotEqual(RunStatus.Cancelled, run.Status);
        Assert.Contains(run.RunId, rig.Dispatcher.CancelRaised);
    }

    /// <summary>A cancel recorded before dispatch stops dispatch from claiming the run (the other half of the race).</summary>
    [Fact]
    public async Task Cancel_RequestRecordedBeforeDispatch_StopsDispatchClaiming()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Queued);
        await rig.Repository.RecordCancellationRequestAsync(run.RunId, Canceller, null);

        Assert.False(await rig.Repository.TryClaimForDispatchAsync(run.RunId));
    }

    /// <summary>A Running run gets the signal and is not touched directly (the orchestration ends it Cancelled).</summary>
    [Theory]
    [InlineData(RunStatus.Dispatched)]
    [InlineData(RunStatus.Running)]
    [InlineData(RunStatus.Paused)]
    [InlineData(RunStatus.Retrying)]
    public async Task Cancel_NonTerminalRun_RaisesTheSignal_AndRecordsTheRequest(RunStatus engineStatus)
    {
        var rig = new Rig();
        var run = await rig.RunAsync(engineStatus);

        await rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, "stop", CancellationToken.None);

        Assert.Contains(run.RunId, rig.Dispatcher.CancelRaised);
        Assert.Equal(("stop"), rig.Repository.CancellationRequests[run.RunId.Value].Reason);
        Assert.Equal(Canceller, rig.Repository.CancellationRequests[run.RunId.Value].RequestedBy);
        Assert.Equal(engineStatus, run.Status);
    }

    /// <summary>A terminal run is refused with RunAlreadyTerminalException (409 at the API) and nothing is recorded.</summary>
    [Theory]
    [InlineData(RunStatus.Completed)]
    [InlineData(RunStatus.Failed)]
    [InlineData(RunStatus.Cancelled)]
    public async Task Cancel_TerminalRun_IsRefused(RunStatus engineStatus)
    {
        var rig = new Rig();
        var run = await rig.RunAsync(engineStatus);

        await Assert.ThrowsAsync<RunAlreadyTerminalException>(() =>
            rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, null, CancellationToken.None));

        Assert.Empty(rig.Repository.CancellationRequests);
        Assert.Empty(rig.Dispatcher.CancelRaised);
    }

    /// <summary>Another tenant's run id is "not found" - the same answer as a run that never existed.</summary>
    [Fact]
    public async Task Cancel_AnotherTenantsRun_IsNotFound()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Running);

        await Assert.ThrowsAsync<RunNotFoundException>(() =>
            rig.Service.RequestCancelAsync(run.RunId, new TenantId(Guid.NewGuid()), Canceller, null, CancellationToken.None));
        await Assert.ThrowsAsync<RunNotFoundException>(() =>
            rig.Service.RequestCancelAsync(RunId.New(), rig.Tenant, Canceller, null, CancellationToken.None));

        Assert.Empty(rig.Dispatcher.CancelRaised);
    }

    /// <summary>A repeat request records nothing new but re-sends the signal, and an over-long reason is cut to the column length.</summary>
    [Fact]
    public async Task Cancel_Repeat_ResendsSignalOnce_PerCall_AndTrimsReason()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Running);

        await rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, new string('x', 900), CancellationToken.None);
        await rig.Service.RequestCancelAsync(run.RunId, rig.Tenant, Canceller, "second", CancellationToken.None);

        Assert.Equal(2, rig.Dispatcher.CancelRaised.Count);
        Assert.Single(rig.Repository.CancellationRequests);
        Assert.Equal(WorkflowRunCanceller.MaxReasonLength, rig.Repository.CancellationRequests[run.RunId.Value].Reason!.Length);
    }

    /// <summary>Run again starts the same workflow with the stored input, linked to the source run, through the normal start path.</summary>
    [Fact]
    public async Task Rerun_StartsTheSameWorkflowWithTheStoredInput_LinkedToTheSource()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Completed, "{\"amount\":5}");
        var workflowId = Guid.NewGuid();
        rig.ListStore.Details = Details(workflowId);

        var newRun = await rig.Service.RerunAsync(run.RunId, rig.Tenant, CancellationToken.None);

        Assert.Equal(rig.RunService.StartResult, newRun);
        var (request, tenant) = rig.RunService.LastStartCall!.Value;
        Assert.Equal(workflowId, request.WorkflowId.Value);
        Assert.Equal("{\"amount\":5}", request.InputPayloadJson);
        Assert.Equal(run.RunId.Value, request.RerunOfRunId);
        Assert.Equal(rig.Tenant, tenant);
        Assert.Equal(RunStatus.Completed, run.Status);
    }

    /// <summary>A run of a soft-deleted workflow is refused with a clear error, while its row still carries the workflow's name.</summary>
    [Fact]
    public async Task Rerun_SoftDeletedWorkflow_IsRefusedWithAClearError()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Completed);
        rig.ListStore.Details = Details(Guid.NewGuid(), deleted: true);

        var ex = await Assert.ThrowsAsync<RunRerunWorkflowDeletedException>(() => rig.Service.RerunAsync(run.RunId, rig.Tenant, CancellationToken.None));

        Assert.Contains("Expenses", ex.Message);
        Assert.Contains("deleted", ex.Message);
        Assert.Null(rig.RunService.LastStartCall);
    }

    /// <summary>A run with no stored input, another tenant's run, and a run whose workflow is unknown are refused or not found, never started blind.</summary>
    [Fact]
    public async Task Rerun_NoStoredInput_OrOtherTenant_IsRefused()
    {
        var rig = new Rig();
        var run = await rig.RunAsync(RunStatus.Completed, input: null!);
        rig.ListStore.Details = Details(Guid.NewGuid());

        await Assert.ThrowsAsync<RunRerunSourceUnavailableException>(() => rig.Service.RerunAsync(run.RunId, rig.Tenant, CancellationToken.None));
        await Assert.ThrowsAsync<RunNotFoundException>(() => rig.Service.RerunAsync(run.RunId, new TenantId(Guid.NewGuid()), CancellationToken.None));
        Assert.Null(rig.RunService.LastStartCall);
    }

    private static RunDetails Details(Guid workflowId, bool deleted = false) =>
        new(workflowId, "Expenses", 3, Guid.NewGuid(), "Finance", "Manual", null, false, null, null, deleted);

    // --- ApprovalInbox ---------------------------------------------------------------------------

    /// <summary>The inbox returns only the tasks the Approvals service said the caller may see, enriched by the tenant-scoped reader.</summary>
    [Fact]
    public async Task Inbox_List_ReturnsOnlyTasksTheApprovalsServiceListed()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var visible = View(Guid.NewGuid());
        var hidden = View(Guid.NewGuid());
        var approvals = new FakeApprovalTaskService { PendingIds = new[] { visible.TaskId } };
        var reader = new FakeApprovalTaskListReader { Items = new[] { visible, hidden } };
        var inbox = new ApprovalInbox(approvals, reader, new FakeRunTraceSource(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var listed = await inbox.ListAsync(tenant, ApprovalListState.Pending, 50);

        Assert.Equal(new[] { visible.TaskId }, listed.Select(t => t.TaskId));
        Assert.Equal(tenant, reader.LastTenantId);
    }

    /// <summary>With nothing visible the enrichment read is skipped entirely.</summary>
    [Fact]
    public async Task Inbox_List_NothingVisible_DoesNotQueryTheReader()
    {
        var reader = new FakeApprovalTaskListReader { Items = new[] { View(Guid.NewGuid()) } };
        var inbox = new ApprovalInbox(new FakeApprovalTaskService(), reader, new FakeRunTraceSource(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        Assert.Empty(await inbox.ListAsync(new TenantId(Guid.NewGuid()), ApprovalListState.Pending, 50));
        Assert.Null(reader.LastTenantId);
    }

    /// <summary>A task outside the caller's visible set is "not found" on read, even when it exists for the tenant.</summary>
    [Fact]
    public async Task Inbox_Get_TaskNotVisibleToCaller_IsNotFound()
    {
        var task = View(Guid.NewGuid());
        var inbox = new ApprovalInbox(new FakeApprovalTaskService(), new FakeApprovalTaskListReader { Items = new[] { task } }, new FakeRunTraceSource(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        await Assert.ThrowsAsync<ApprovalTaskNotFoundException>(() => inbox.GetAsync(new TenantId(Guid.NewGuid()), task.TaskId));
    }

    /// <summary>A visible task is returned with the run's input, and long input is shortened and flagged.</summary>
    [Fact]
    public async Task Inbox_Get_VisibleTask_ReturnsDetail_AndTruncatesLongInput()
    {
        var task = View(Guid.NewGuid());
        var approvals = new FakeApprovalTaskService { PendingIds = new[] { task.TaskId } };
        var reader = new FakeApprovalTaskListReader { Items = new[] { task }, RunInput = new string('a', ApprovalInbox.MaxDisplayLength + 50) };
        var inbox = new ApprovalInbox(approvals, reader, new FakeRunTraceSource(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var detail = await inbox.GetAsync(new TenantId(Guid.NewGuid()), task.TaskId);

        Assert.Equal(task.TaskId, detail.Task.TaskId);
        Assert.True(detail.Truncated);
        Assert.Equal(ApprovalInbox.MaxDisplayLength, detail.RunInputJson!.Length);
    }

    private static ApprovalTaskView View(Guid id) =>
        new(id, Guid.NewGuid(), "Gate", "Manager approval", "Role", "Approver", "Pending", DateTime.UtcNow, DateTime.UtcNow.AddHours(1),
            Guid.NewGuid(), "Expenses", 1, null, null, null, null, null);
}
