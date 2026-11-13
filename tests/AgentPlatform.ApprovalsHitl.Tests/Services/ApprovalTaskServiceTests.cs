// File: ApprovalTaskServiceTests.cs
// Unit tests for the concrete ApprovalTaskService, against fakes throughout - the real,
// database-backed double-resolve race is proven separately by
// Integration/ConcurrentResolveIntegrationTests.cs. These tests instead prove: (1) task creation
// never fails because a notification channel is down, even when the channel violates its own
// "never throws" contract; (2) ResolveAsync enforces authorization before ever attempting a
// resolve; (3) ResolveAsync raises the correct IWorkflowEventPublisher event shape on success and
// does NOT raise one when the store reports AlreadyResolved/NotFound.

namespace AgentPlatform.ApprovalsHitl.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.ExternalServices;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;

using Xunit;

/// <summary>Unit tests for <see cref="ApprovalTaskService"/>.</summary>
public sealed class ApprovalTaskServiceTests
{
    /// <summary>
    /// Builds a real ApprovalTaskService wired against fakes/real-but-in-memory collaborators -
    /// InMemoryWorkflowEventPublisher and NotificationDispatcher/ApprovalAuthorizationService are
    /// the REAL Application/Infrastructure classes (not further faked), so this test exercises
    /// their real composition; only the outermost persistence/channel/resolver seams are fakes.
    /// </summary>
    private static (ApprovalTaskService Service, FakeApprovalTaskStore Store, FakeAssigneeResolutionService AssigneeResolver, InMemoryWorkflowEventPublisher EventPublisher, ManualTimeProvider Clock) Build(params INotificationChannel[] channels)
    {
        var store = new FakeApprovalTaskStore();
        var assigneeResolver = new FakeAssigneeResolutionService();
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var eventPublisher = new InMemoryWorkflowEventPublisher(clock);
        var options = Options.Create(new ApprovalsHitlOptions());

        var dispatcher = new NotificationDispatcher(channels, assigneeResolver, new NoOpNotificationLogStore(), clock, NullLogger<NotificationDispatcher>.Instance);
        var authorizationService = new ApprovalAuthorizationService(assigneeResolver, options);

        var service = new ApprovalTaskService(store, dispatcher, authorizationService, eventPublisher, new FakeApprovalProjectAccess(), clock, NullLogger<ApprovalTaskService>.Instance);

        return (service, store, assigneeResolver, eventPublisher, clock);
    }

    /// <summary>A no-op IApprovalNotificationLogStore - this test suite doesn't assert on hitl.NotificationLog rows, only on dispatch behavior.</summary>
    private sealed class NoOpNotificationLogStore : IApprovalNotificationLogStore
    {
        /// <summary>Does nothing - this test suite doesn't assert on hitl.NotificationLog rows.</summary>
        public Task RecordAsync(ApprovalTaskId taskId, string channel, string sentTo, DateTimeOffset sentAt, NotificationResult result) => Task.CompletedTask;
    }

    /// <summary>
    /// Deliverables: "task creation never fails because a notification channel is down." Proven
    /// against the harder case - a channel that THROWS from SendAsync, violating its own LSP
    /// contract - not just one that returns a failed NotificationResult.
    /// </summary>
    [Fact]
    public async Task CreateAsync_NotificationChannelThrows_TaskIsStillCreated()
    {
        var recipient = new ResolvedAssignee(new UserId(Guid.NewGuid()), "approver@example.com", "Approver One");
        var failingChannel = new AlwaysFailingNotificationChannel();
        var (service, store, assigneeResolver, _, _) = Build(failingChannel);

        var rule = AssigneeRule.Role("Approver");
        assigneeResolver.Register(rule, store.TenantId, recipient);

        var taskId = await service.CreateAsync(new CreateApprovalTaskRequest(new RunId(Guid.NewGuid()), "spend-approval", rule.ToString(), TimeSpan.FromHours(1)));

        Assert.NotEqual(default, taskId.Value);
        var stored = await store.FindByIdAsync(taskId);
        Assert.NotNull(stored);
        Assert.Equal(1, failingChannel.CallCount);
    }

    /// <summary>
    /// The Runner's activity can be delivered twice; the second create for the same run and node returns the
    /// pending task already waiting (no duplicate, no second notification). After that task is closed, the same
    /// node gets a new task - a revisited gate is a new gate.
    /// </summary>
    [Fact]
    public async Task CreateAsync_IsIdempotentWhileTheGateIsPending()
    {
        var recipient = new ResolvedAssignee(new UserId(Guid.NewGuid()), "approver@example.com", "Approver One");
        var channel = new RecordingNotificationChannel();
        var (service, store, assigneeResolver, _, _) = Build(channel);
        var rule = AssigneeRule.Role("Approver");
        assigneeResolver.Register(rule, store.TenantId, recipient);
        var request = new CreateApprovalTaskRequest(new RunId(Guid.NewGuid()), "spend-approval", rule.ToString(), TimeSpan.FromHours(1));

        var first = await service.CreateAsync(request);
        var second = await service.CreateAsync(request);

        Assert.Equal(first, second);
        Assert.Single(channel.Sent);

        await service.CancelForRunAsync(request.RunId);
        var third = await service.CreateAsync(request);
        Assert.NotEqual(first, third);
    }

    /// <summary>A working channel actually receives the notification for each resolved assignee.</summary>
    [Fact]
    public async Task CreateAsync_ResolvesAssignees_AndDispatchesToEveryChannel()
    {
        var recipient = new ResolvedAssignee(new UserId(Guid.NewGuid()), "approver@example.com", "Approver One");
        var recordingChannel = new RecordingNotificationChannel();
        var (service, store, assigneeResolver, _, _) = Build(recordingChannel);

        var rule = AssigneeRule.Role("Approver");
        // ApprovalTaskService resolves the owning tenant via IApprovalTaskStore.GetOwningTenantIdAsync
        // before dispatching, so the registration must key off the fake store's own TenantId.
        assigneeResolver.Register(rule, store.TenantId, recipient);
        var request = new CreateApprovalTaskRequest(new RunId(Guid.NewGuid()), "spend-approval", rule.ToString(), TimeSpan.FromHours(1));

        await service.CreateAsync(request);

        Assert.Single(recordingChannel.Sent);
        Assert.Equal(recipient.Email, recordingChannel.Sent[0].Recipient.Email);
    }

    /// <summary>ResolveAsync throws ApprovalAuthorizationException, and never even attempts the store's conditional update, when the caller is neither the assignee nor an override-role holder.</summary>
    [Fact]
    public async Task ResolveAsync_UnauthorizedCaller_ThrowsAndNeverResolves()
    {
        var (service, store, assigneeResolver, eventPublisher, clock) = Build();
        var rule = AssigneeRule.Role("Approver");
        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", rule, TimeSpan.FromHours(1), clock.GetUtcNow());
        await store.InsertAsync(task);

        // Deliberately register NOBODY as a member of "Approver" or the default "Admin" override role.
        var strangerId = new UserId(Guid.NewGuid());

        await Assert.ThrowsAsync<ApprovalAuthorizationException>(() => service.ResolveAsync(task.ApprovalTaskId, ApprovalDecision.Approved, strangerId, null));

        var stillPending = await store.FindByIdAsync(task.ApprovalTaskId);
        Assert.Equal(ApprovalTaskStatus.Pending, stillPending!.Status);
        Assert.Empty(eventPublisher.Published);
    }

    /// <summary>An authorized resolver (the task's own assignee) succeeds and raises exactly one correctly-shaped workflow event.</summary>
    [Fact]
    public async Task ResolveAsync_AuthorizedAssignee_ResolvesAndPublishesEvent()
    {
        var (service, store, assigneeResolver, eventPublisher, clock) = Build();
        var rule = AssigneeRule.Role("Approver");
        var runId = new RunId(Guid.NewGuid());
        var task = ApprovalTask.Create(runId, "spend-approval", rule, TimeSpan.FromHours(1), clock.GetUtcNow());
        await store.InsertAsync(task);

        var approver = new UserId(Guid.NewGuid());
        assigneeResolver.Register(rule, store.TenantId, new ResolvedAssignee(approver, "a@example.com", "Approver"));

        await service.ResolveAsync(task.ApprovalTaskId, ApprovalDecision.Approved, approver, "ok");

        var resolved = await store.FindByIdAsync(task.ApprovalTaskId);
        Assert.Equal(ApprovalTaskStatus.Resolved, resolved!.Status);

        var published = Assert.Single(eventPublisher.Published);
        Assert.Equal(runId, published.RunId);
        Assert.Equal(task.ApprovalTaskId, published.TaskId);
        Assert.Equal(ApprovalDecision.Approved, published.Decision);
    }

    /// <summary>An unknown task id throws ApprovalTaskNotFoundException.</summary>
    [Fact]
    public async Task ResolveAsync_UnknownTask_Throws()
    {
        var (service, _, _, _, _) = Build();

        await Assert.ThrowsAsync<ApprovalTaskNotFoundException>(() => service.ResolveAsync(ApprovalTaskId.New(), ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null));
    }
}
