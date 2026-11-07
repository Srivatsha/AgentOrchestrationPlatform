// File: DtfReconcilingWorkflowRunReaderTests.cs
// Unit tests for DtfReconcilingWorkflowRunReader against fakes for both ports it composes.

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

/// <summary>Unit tests for <see cref="DtfReconcilingWorkflowRunReader"/> against fakes for both ports it composes.</summary>
public sealed class DtfReconcilingWorkflowRunReaderTests
{
    /// <summary>Verifies a run absent from the repository throws RunNotFoundException, never attempting a DTF status query.</summary>
    [Fact]
    public async Task GetAsync_RunNotFoundInRepository_ThrowsRunNotFoundException()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher();
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        await Assert.ThrowsAsync<RunNotFoundException>(() =>
            reader.GetAsync(RunId.New(), new TenantId(Guid.NewGuid())));
    }

    /// <summary>Verifies a changed observed status is written back to the repository and reflected in the returned summary.</summary>
    [Fact]
    public async Task GetAsync_StatusChanged_PersistsReconciledStatus_AndReturnsFreshSummary()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher();
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        await repository.InsertAsync(run, "{}");

        dispatcher.StatusToReturn = (RunStatus.Completed, "{\"result\":true}");

        var summary = await reader.GetAsync(run.RunId, tenantId);

        Assert.Equal(RunStatus.Completed, summary.Status);
        Assert.Equal("{\"result\":true}", summary.OutputPayloadJson);
        Assert.Single(repository.Updated);
        Assert.Equal(RunStatus.Completed, repository.Updated[0].Run.Status);
    }

    /// <summary>Verifies an observed status matching what's already persisted results in no repository write.</summary>
    [Fact]
    public async Task GetAsync_StatusUnchanged_DoesNotWriteBack()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher();
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        await repository.InsertAsync(run, "{}");

        dispatcher.StatusToReturn = (RunStatus.Queued, null);

        await reader.GetAsync(run.RunId, tenantId);

        Assert.Empty(repository.Updated);
    }

    /// <summary>Verifies a dispatcher reporting no observed DTF instance yet (null status) falls back to the persisted status without throwing or writing back.</summary>
    [Fact]
    public async Task GetAsync_NoDtfInstanceObservedYet_ReturnsPersistedStatus_WithoutThrowing()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (null, null) };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        await repository.InsertAsync(run, "{}");

        var summary = await reader.GetAsync(run.RunId, tenantId);

        Assert.Equal(RunStatus.Queued, summary.Status);
        Assert.Empty(repository.Updated);
    }

    /// <summary>Verifies an unfinished observed status is returned to the caller but never persisted: the Runner owns those writes.</summary>
    [Theory]
    [InlineData(RunStatus.Running)]
    [InlineData(RunStatus.Paused)]
    [InlineData(RunStatus.Retrying)]
    [InlineData(RunStatus.Dispatched)]
    public async Task GetAsync_UnfinishedObservedStatus_IsReturned_ButNotPersisted(RunStatus observed)
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (observed, null) };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        await repository.InsertAsync(run, "{}");

        var summary = await reader.GetAsync(run.RunId, tenantId);

        Assert.Equal(observed, summary.Status);
        Assert.Empty(repository.Updated);
    }

    /// <summary>Verifies a stored Paused or Retrying row is not replaced by the engine's Running in the single-run read (a generic wait reads as Running).</summary>
    [Theory]
    [InlineData(RunStatus.Paused)]
    [InlineData(RunStatus.Retrying)]
    public async Task GetAsync_StoredPausedOrRetrying_EngineRunning_ReturnsStoredStatus(RunStatus stored)
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (RunStatus.Running, null) };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var started = DateTime.UtcNow.AddMinutes(-1);
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), null, stored, started, null);
        await repository.InsertAsync(run, "{}");

        var summary = await reader.GetAsync(run.RunId, tenantId);

        Assert.Equal(stored, summary.Status);
        Assert.Empty(repository.Updated);
    }

    /// <summary>Verifies a terminal observation still wins over a stored Paused row.</summary>
    [Fact]
    public async Task GetAsync_StoredPaused_EngineFailed_FinalWins()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (RunStatus.Failed, null) };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var tenantId = new TenantId(Guid.NewGuid());
        var run = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), null, RunStatus.Paused, DateTime.UtcNow.AddMinutes(-1), null);
        await repository.InsertAsync(run, "{}");

        var summary = await reader.GetAsync(run.RunId, tenantId);

        Assert.Equal(RunStatus.Failed, summary.Status);
    }

    /// <summary>Verifies a list makes no engine read: statuses are the stored ones.</summary>
    [Fact]
    public async Task ListAsync_ReturnsStoredStatuses_WithoutReadingTheEngine()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (RunStatus.Completed, "{}") };
        var rowId = Guid.NewGuid();
        var store = new FakeRunListStore
        {
            Rows = new[] { new RunListRow(new RunId(rowId), RunStatus.Paused, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, null, new RunDetails(null, null, null, null, null, "Manual", null, false, null)) }
        };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, store, NullLogger<DtfReconcilingWorkflowRunReader>.Instance);

        var page = await reader.ListAsync(new TenantId(Guid.NewGuid()), new RunListFilter(), 50, 0);

        Assert.Equal(RunStatus.Paused, Assert.Single(page).Status);
        Assert.Equal(0, dispatcher.StatusReadCount);
        Assert.Empty(repository.Updated);
    }
}
