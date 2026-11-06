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

        public Task<int> CancelForRunAsync(RunId runId) => Task.FromResult(0);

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

    /// <summary>Builds a <see cref="NodeContext"/> for the "HumanApproval" node, either for its first invocation (<paramref name="externalEventPayloadJson"/> null) or its second, post-resolution one.</summary>
    /// <param name="externalEventPayloadJson">The resolved event's payload for a second invocation, or null for the first.</param>
    /// <returns>A <see cref="NodeContext"/> ready to pass to <see cref="HumanApprovalNodeExecutor.ExecuteAsync"/>.</returns>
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

    /// <summary>
    /// REVISION CYCLE 1: the second invocation also resolves correctly from
    /// <see cref="Infrastructure.ExternalServices.DurableTaskWorkflowEventPublisher"/>'s own,
    /// current wire shape - a JSON object carrying both the decision code and the resolved
    /// approval task's id (see that class's own header for why the task id was added) - not just
    /// the legacy bare/quoted-string shapes the theory above covers.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_SecondInvocation_ResolvesFromJsonObjectPayloadWithTaskId()
    {
        var fakeService = new FakeApprovalTaskService();
        var sut = new HumanApprovalNodeExecutor(fakeService, NullLogger<HumanApprovalNodeExecutor>.Instance);
        var payload = $"{{\"decisionCode\":\"Approved\",\"approvalTaskId\":\"{Guid.NewGuid()}\"}}";
        var context = BuildContext(externalEventPayloadJson: payload);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Contains("Approved", result.OutputPayloadJson);
    }

    /// <summary>
    /// REGRESSION TEST (REVISION CYCLE 1): proves the executor resolves correctly from the EXACT
    /// wire shape <see cref="Infrastructure.ExternalServices.DurableTaskWorkflowEventPublisher"/>
    /// actually produces - <c>System.Text.Json</c>'s default <c>JsonSerializer.Serialize</c> (no
    /// naming policy configured) emits a .NET record's own PascalCase property names verbatim
    /// ("DecisionCode"/"ApprovalTaskId"), NOT camelCase. A case-sensitive property lookup on the
    /// consuming side silently failed to match this real shape and handed the whole undecoded JSON
    /// object to <c>ApprovalDecisionExtensions.ParseCode</c> - caught only by actually running
    /// WorkflowReplayTests.cs end to end against the real publisher (every run failed with "Unknown
    /// Decision value"), not by the lowercase-keyed test above, which happened to dodge the bug.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_SecondInvocation_ResolvesFromRealPublisherPascalCasePayload()
    {
        var fakeService = new FakeApprovalTaskService();
        var sut = new HumanApprovalNodeExecutor(fakeService, NullLogger<HumanApprovalNodeExecutor>.Instance);
        var payload = $"{{\"DecisionCode\":\"Approved\",\"ApprovalTaskId\":\"{Guid.NewGuid()}\"}}";
        var context = BuildContext(externalEventPayloadJson: payload);

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Contains("\"decision\":\"Approved\"", result.OutputPayloadJson);
    }
}
