// File: SlaMonitorSweepServiceTests.cs
// Unit tests for SlaMonitorSweepService, proving this chunk's own Definition of Done item
// verbatim: "SLA monitor tested with a fake clock, not real elapsed time." Every test here uses
// ManualTimeProvider.Advance to simulate the passage of time - there is no Task.Delay,
// Thread.Sleep, or real wall-clock wait anywhere in this file, so the whole suite runs in
// milliseconds regardless of how long the simulated SLA window is.

namespace AgentPlatform.ApprovalsHitl.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;

using Xunit;

/// <summary>Unit tests for <see cref="SlaMonitorSweepService"/>, using a fake clock throughout.</summary>
public sealed class SlaMonitorSweepServiceTests
{
    /// <summary>
    /// A task still well within its SLA window is not escalated by a sweep run at creation time.
    /// </summary>
    [Fact]
    public async Task RunSweepAsync_TaskNotYetBreached_IsNotEscalated()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new FakeApprovalTaskStore();
        var escalationStore = new FakeSlaEscalationStore();
        var assigneeResolver = new FakeAssigneeResolutionService();
        var dispatcher = new RecordingDispatcher();
        var sweep = BuildSweep(store, escalationStore, assigneeResolver, dispatcher, clock);

        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(4), clock.GetUtcNow());
        await store.InsertAsync(task);

        // Advance well short of the 4-hour SLA window - no real wait, purely a fake-clock step.
        clock.Advance(TimeSpan.FromHours(1));

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.Equal(0, escalatedCount);
        Assert.Empty(escalationStore.Recorded);
    }

    /// <summary>
    /// A task whose SLA deadline the fake clock has been advanced past IS escalated: a real
    /// SlaEscalations row is recorded and the configured override/escalation role is notified.
    /// </summary>
    [Fact]
    public async Task RunSweepAsync_TaskPastSlaDeadline_IsEscalatedToConfiguredRole()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new FakeApprovalTaskStore();
        var escalationStore = new FakeSlaEscalationStore();
        var assigneeResolver = new FakeAssigneeResolutionService();
        var dispatcher = new RecordingDispatcher();
        var sweep = BuildSweep(store, escalationStore, assigneeResolver, dispatcher, clock);

        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(4), clock.GetUtcNow());
        await store.InsertAsync(task);

        var manager = new ResolvedAssignee(new UserId(Guid.NewGuid()), "manager@example.com", "The Manager");
        assigneeResolver.Register(AssigneeRule.Role("Admin"), store.TenantId, manager); // "Admin" is ApprovalsHitlOptions' default EscalationRoleName.

        // Advance PAST the 4-hour SLA window - the only way this sweep would ever see a breach.
        clock.Advance(TimeSpan.FromHours(5));

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.Equal(1, escalatedCount);
        var recorded = Assert.Single(escalationStore.Recorded);
        Assert.Equal(task.ApprovalTaskId, recorded.TaskId);
        Assert.Equal(manager.UserId, recorded.EscalatedTo);
        Assert.Single(dispatcher.DispatchedTasks);
    }

    /// <summary>A task already escalated once is not escalated again on a later sweep, even if still breached and still Pending.</summary>
    [Fact]
    public async Task RunSweepAsync_TaskAlreadyEscalated_IsNotEscalatedAgain()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new FakeApprovalTaskStore();
        var escalationStore = new FakeSlaEscalationStore();
        var assigneeResolver = new FakeAssigneeResolutionService();
        var dispatcher = new RecordingDispatcher();
        var sweep = BuildSweep(store, escalationStore, assigneeResolver, dispatcher, clock);

        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromMinutes(1), clock.GetUtcNow());
        await store.InsertAsync(task);
        store.MarkEscalated(task.ApprovalTaskId);

        clock.Advance(TimeSpan.FromHours(1));

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.Equal(0, escalatedCount);
    }

    /// <summary>A resolved task is silently excluded from escalation, satisfying the Deliverables' "cancelling pending escalation notifications on resolution" by construction - see ISlaEscalationStore.cs's header.</summary>
    [Fact]
    public async Task RunSweepAsync_ResolvedTask_IsNeverEscalated_EvenPastItsOriginalDeadline()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new FakeApprovalTaskStore();
        var escalationStore = new FakeSlaEscalationStore();
        var assigneeResolver = new FakeAssigneeResolutionService();
        var dispatcher = new RecordingDispatcher();
        var sweep = BuildSweep(store, escalationStore, assigneeResolver, dispatcher, clock);

        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromMinutes(30), clock.GetUtcNow());
        await store.InsertAsync(task);

        // Resolved BEFORE the sweep ever runs - simulating a human deciding just in time.
        await store.TryResolveAsync(task.ApprovalTaskId, ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null, clock.GetUtcNow());

        clock.Advance(TimeSpan.FromHours(2));

        var escalatedCount = await sweep.RunSweepAsync(CancellationToken.None);

        Assert.Equal(0, escalatedCount);
        Assert.Empty(escalationStore.Recorded);
    }

    /// <summary>Builds a real SlaMonitorSweepService against the given fakes.</summary>
    private static SlaMonitorSweepService BuildSweep(IApprovalTaskStore store, ISlaEscalationStore escalationStore, IAssigneeResolutionService assigneeResolver, INotificationDispatcher dispatcher, TimeProvider clock) =>
        new(store, escalationStore, assigneeResolver, dispatcher, clock, Options.Create(new ApprovalsHitlOptions()), NullLogger<SlaMonitorSweepService>.Instance);

    /// <summary>Records every task this dispatcher was asked to notify about, without touching any real channel.</summary>
    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        /// <summary>Every task this dispatcher was asked to notify about, in order.</summary>
        public List<ApprovalTask> DispatchedTasks { get; } = new();

        /// <summary>Records <paramref name="task"/> without touching any real channel.</summary>
        /// <param name="task">The task to record.</param>
        /// <param name="tenantId">Unused; present to satisfy <see cref="INotificationDispatcher"/>.</param>
        /// <param name="cancellationToken">Unused; present to satisfy <see cref="INotificationDispatcher"/>.</param>
        public Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken)
        {
            DispatchedTasks.Add(task);
            return Task.CompletedTask;
        }
    }
}
