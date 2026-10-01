// File: HumanApprovalNodeExecutorTests.cs
// Unit tests for the real HumanApprovalNodeExecutor's two-invocation protocol, isolated from DTF
// and from the real ApprovalsHitl.Api's own HTTP transport via a fake IApprovalTaskService - the
// real HTTP adapter (HttpApprovalTaskServiceClient) is exercised for real, separately, in
// Infrastructure/HttpApprovalTaskServiceClientRealIntegrationTests.cs and in the big replay test.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Exercises the real <see cref="HumanApprovalNodeExecutor"/> against a fake <see cref="IApprovalTaskService"/>.</summary>
public sealed class HumanApprovalNodeExecutorTests
{
    /// <summary>A minimal fake standing in only for the real, separately-deployed ApprovalsHitl.Api's HTTP surface.</summary>
    private sealed class FakeApprovalTaskService : IApprovalTaskService
    {
        public CreateApprovalTaskRequest? LastRequest { get; private set; }
        public ApprovalTaskId TaskIdToReturn { get; set; } = ApprovalTaskId.New();
        public bool ThrowOnCreate { get; set; }

        public Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request)
        {
            if (ThrowOnCreate)
            {
                throw new HttpRequestException("simulated failure");
            }

            LastRequest = request;
            return Task.FromResult(TaskIdToReturn);
        }

        public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) =>
            throw new NotSupportedException();
    }

    private static NodeContext BuildContext(string? externalEventPayloadJson) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "HumanApproval",
        NodeType: HumanApprovalNodeExecutor.NodeType,
        Properties: new Dictionary<string, string> { ["AssigneeRule"] = "role:Approver", ["SlaWindowMinutes"] = "60" },
        NodeVisitCount: 1,
        PreviousOutputPayloadJson: null,
        ExternalEventPayloadJson: externalEventPayloadJson);

    /// <summary>The first invocation creates a real approval task and asks the orchestrator to suspend - never resolving a routing outcome itself.</summary>
    [Fact]
    public async Task ExecuteAsync_FirstInvocation_CreatesTaskAndReturnsAwaitingExternalEvent()
    {
        var fakeService = new FakeApprovalTaskService();
        var sut = new HumanApprovalNodeExecutor(fakeService, NullLogger<HumanApprovalNodeExecutor>.Instance);
        var context = BuildContext(externalEventPayloadJson: null);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.AwaitingExternalEvent, result.Status);
        Assert.Equal(WorkflowOrchestration.ApprovalResolvedEventName, result.ExternalEventName);
        Assert.NotNull(fakeService.LastRequest);
        Assert.Equal("role:Approver", fakeService.LastRequest!.AssigneeRule);
        Assert.Equal(TimeSpan.FromMinutes(60), fakeService.LastRequest.SlaWindow);
    }

    /// <summary>A failure creating the task is wrapped into a categorized, transient NodeResult.Failed - never an uncaught exception.</summary>
    [Fact]
    public async Task ExecuteAsync_CreateFails_ReturnsCategorizedFailure()
    {
        var fakeService = new FakeApprovalTaskService { ThrowOnCreate = true };
        var sut = new HumanApprovalNodeExecutor(fakeService, NullLogger<HumanApprovalNodeExecutor>.Instance);
        var context = BuildContext(externalEventPayloadJson: null);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.NotNull(result.ErrorCategory);
    }

    /// <summary>The second invocation (after the orchestrator's own wait resolved) reads the decision and always reports Succeeded - the downstream decision node, not this executor, branches on Approved-vs-Rejected.</summary>
    [Theory]
    [InlineData("Approved")]
    [InlineData("Rejected")]
    [InlineData("\"Approved\"")]
    public async Task ExecuteAsync_SecondInvocation_ResolvesFromEventPayload(string rawPayload)
    {
        var fakeService = new FakeApprovalTaskService();
        var sut = new HumanApprovalNodeExecutor(fakeService, NullLogger<HumanApprovalNodeExecutor>.Instance);
        var context = BuildContext(externalEventPayloadJson: rawPayload);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Contains(rawPayload.Trim('"'), result.OutputPayloadJson);
    }
}
