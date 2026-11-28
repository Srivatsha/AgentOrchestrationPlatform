// File: RunFailureStatusTests.cs
// Unit tests for how the Gateway reads a run the Runner stopped on a failed step (build-run-failure-status), each against the
// REAL class: DurableTaskWorkflowRunDispatcher.MapStatus (the engine's Completed plus a failed-step output reads Failed, and
// Cancelled still wins), RunFailureReader, DtfReconcilingWorkflowRunReader (the run detail's failure fields), the redacting reader
// and RunTimelineService (the outcome names the step). Fakes only stand in for the ports those classes compose.
// MapStatus is private, so it is called by reflection; it is the one place the engine state becomes a platform status.

using System.Reflection;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Tests of the Gateway's reading of a run that stopped on a failed step.</summary>
public sealed class RunFailureStatusTests
{
    private const string FailedOutput =
        "{\"FinalNodeId\":\"read\",\"Succeeded\":false,\"OutputSummary\":\"The table could not be opened\",\"Cancelled\":false,\"CancelReason\":null,"
        + "\"FailedNodeId\":\"read\",\"FailedNodeName\":\"Read table\",\"FailureReason\":\"The table could not be opened\",\"FailureCategory\":\"ToolFailure\"}";

    private static RunStatus MapStatus(OrchestrationStatus status, string? output) =>
        (RunStatus)typeof(DurableTaskWorkflowRunDispatcher)
            .GetMethod("MapStatus", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object?[] { status, output, false, false })!;

    /// <summary>The engine says Completed and the output names a failed step: the run reads Failed.</summary>
    [Fact]
    public void MapStatus_CompletedWithFailedStepOutput_IsFailed() =>
        Assert.Equal(RunStatus.Failed, MapStatus(OrchestrationStatus.Completed, FailedOutput));

    /// <summary>A Completed output with no failed step (or one recorded before the fields existed) still reads Completed.</summary>
    [Theory]
    [InlineData("{\"FinalNodeId\":\"end\",\"Succeeded\":true}")]
    [InlineData("{\"FinalNodeId\":\"end\",\"Succeeded\":false,\"OutputSummary\":\"decision said no\"}")]
    [InlineData(null)]
    [InlineData("not json")]
    public void MapStatus_CompletedWithoutFailedStep_IsCompleted(string? output) =>
        Assert.Equal(RunStatus.Completed, MapStatus(OrchestrationStatus.Completed, output));

    /// <summary>Cancelled wins over Failed when an output somehow carries both.</summary>
    [Fact]
    public void MapStatus_CancelledAndFailed_IsCancelled() =>
        Assert.Equal(RunStatus.Cancelled, MapStatus(OrchestrationStatus.Completed, "{\"Cancelled\":true,\"FailedNodeId\":\"x\"}"));

    /// <summary>The reader extracts id, name and reason; the name falls back to the id; a missing id means no failure.</summary>
    [Fact]
    public void RunFailureReader_ReadsTheFailedStep()
    {
        var failure = RunFailureReader.FromOutput(FailedOutput)!;
        Assert.Equal("read", failure.StepId);
        Assert.Equal("Read table", failure.StepName);
        Assert.Equal("The table could not be opened", failure.Reason);
        Assert.Equal("n1", RunFailureReader.FromOutput("{\"FailedNodeId\":\"n1\"}")!.StepName);
        Assert.Null(RunFailureReader.FromOutput("{\"FailureReason\":\"x\"}"));
        Assert.Null(RunFailureReader.FromOutput("[]"));
        Assert.Null(RunFailureReader.FromOutput(null));
    }

    /// <summary>The run detail read carries the failed step for a Failed run, and nothing for a Completed one.</summary>
    [Fact]
    public async Task ReconcilingReader_FailedRun_ExposesTheFailedStep_CompletedRunDoesNot()
    {
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher();
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);
        var tenantId = new TenantId(Guid.NewGuid());
        var failed = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        var completed = new WorkflowRun(RunId.New(), tenantId, new WorkflowVersionId(Guid.NewGuid()), triggerId: null);
        await repository.InsertAsync(failed, "{}");
        await repository.InsertAsync(completed, "{}");

        dispatcher.StatusToReturn = (RunStatus.Failed, FailedOutput);
        var failedSummary = await reader.GetAsync(failed.RunId, tenantId);
        dispatcher.StatusToReturn = (RunStatus.Completed, "{\"FinalNodeId\":\"end\",\"Succeeded\":true}");
        var completedSummary = await reader.GetAsync(completed.RunId, tenantId);

        Assert.Equal(RunStatus.Failed, failedSummary.Status);
        Assert.Equal("read", failedSummary.Failure!.StepId);
        Assert.Equal("Read table", failedSummary.Failure.StepName);
        Assert.Equal("The table could not be opened", failedSummary.Failure.Reason);
        Assert.Null(completedSummary.Failure);
    }

    /// <summary>The timeline's outcome for a Failed run names the step and the reason, instead of the engine's "no detail" text.</summary>
    [Fact]
    public async Task Timeline_FailedRunWithAFailedStep_NamesTheStepAndReason()
    {
        var summary = new RunSummary(RunId.New(), RunStatus.Failed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, FailedOutput,
            Failure: new RunFailure("read", "Read table", "The table could not be opened"));
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = summary },
            new FakeRunTraceSource { Trace = new RunTrace("[]", null) },
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(summary.RunId, new TenantId(Guid.NewGuid()));

        Assert.Equal("Failed", timeline.Outcome);
        Assert.Equal("The table could not be opened", timeline.OutcomeSummary);
        Assert.Equal("read", timeline.FinalNodeId);
        Assert.Equal("read", timeline.Failure!.StepId);
        Assert.Equal("Read table", timeline.Failure.StepName);
    }

    /// <summary>The redacting reader keeps the failed step on the run it returns.</summary>
    [Fact]
    public async Task RedactingReader_KeepsTheFailedStep()
    {
        var summary = new RunSummary(RunId.New(), RunStatus.Failed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, FailedOutput,
            Failure: new RunFailure("read", "Read table", "The table could not be opened"));
        var reader = new RedactingWorkflowRunReader(
            new FakeWorkflowRunReader { ResultSummary = summary },
            new PassThroughRunPayloadRedactor(), new FakeRunTraceSource { Trace = new RunTrace("[]", null) }, new NoSecretsMaskerFactory());

        var read = await reader.GetAsync(summary.RunId, new TenantId(Guid.NewGuid()));

        Assert.Equal("read", read.Failure!.StepId);
        Assert.Equal("The table could not be opened", read.Failure.Reason);
    }
}
