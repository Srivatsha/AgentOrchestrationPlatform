// File: SlaMonitorSweepAuditTests.cs
// build-platform-audit QA-06: the SLA sweep's use of the escalation audit port, with a fake clock and a recording port (no real time passes):
//   * an overdue task with administrators is audited once, with the recipient count and no reason;
//   * an overdue task with no administrator is audited once with 0 recipients and NO_ADMINISTRATOR;
//   * a port that throws never stops the sweep: every overdue task is still escalated.

namespace AgentPlatform.ApprovalsHitl.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Application.Services;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;

using Xunit;

/// <summary>The SLA sweep's escalation audit; see this file's header.</summary>
public sealed class SlaMonitorSweepAuditTests
{
    /// <summary>One call the recording port received.</summary>
    /// <param name="TenantId">The tenant.</param>
    /// <param name="RunId">The run.</param>
    /// <param name="TaskId">The task.</param>
    /// <param name="Recipients">The recipient count.</param>
    /// <param name="ReasonCode">The reason code, or null.</param>
    private sealed record Call(Guid TenantId, Guid RunId, Guid TaskId, int Recipients, string? ReasonCode);

    /// <summary>Records every escalation call; optionally throws after recording.</summary>
    private sealed class RecordingAudit : IApprovalEscalationAudit
    {
        public RecordingAudit(bool throws = false) => Throws = throws;

        public bool Throws { get; }

        public List<Call> Calls { get; } = new();

        public Task RecordEscalationAsync(Guid tenantId, Guid runId, Guid taskId, int recipients, string? reasonCode, CancellationToken cancellationToken)
        {
            Calls.Add(new Call(tenantId, runId, taskId, recipients, reasonCode));
            return Throws ? throw new InvalidOperationException("audit store down") : Task.CompletedTask;
        }
    }

    /// <summary>Does nothing (no channel).</summary>
    private sealed class NullDispatcher : INotificationDispatcher
    {
        public Task DispatchAsync(ApprovalTask task, Guid tenantId, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static (SlaMonitorSweepService Sweep, FakeApprovalTaskStore Store, FakeAssigneeResolutionService Resolver, ManualTimeProvider Clock) Build(IApprovalEscalationAudit audit)
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new FakeApprovalTaskStore();
        var resolver = new FakeAssigneeResolutionService();
        var sweep = new SlaMonitorSweepService(store, new FakeSlaEscalationStore(), resolver, new NullDispatcher(), clock, NullLogger<SlaMonitorSweepService>.Instance, audit);
        return (sweep, store, resolver, clock);
    }

    private static async Task<ApprovalTask> OverdueAsync(FakeApprovalTaskStore store, ManualTimeProvider clock)
    {
        var task = ApprovalTask.Create(new RunId(Guid.NewGuid()), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromMinutes(5), clock.GetUtcNow());
        await store.InsertAsync(task);
        return task;
    }

    /// <summary>An overdue task with administrators is audited once with the recipient count and no reason.</summary>
    [Fact]
    public async Task OverdueTask_WithAdministrators_IsAuditedOnce_WithRecipients()
    {
        var audit = new RecordingAudit();
        var (sweep, store, resolver, clock) = Build(audit);
        var task = await OverdueAsync(store, clock);
        resolver.RegisterAdministrators(store.TenantId, new ResolvedAssignee(new UserId(Guid.NewGuid()), "a@example.com", "A"), new ResolvedAssignee(new UserId(Guid.NewGuid()), "b@example.com", "B"));
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(1, await sweep.RunSweepAsync(CancellationToken.None));

        var call = Assert.Single(audit.Calls);
        Assert.Equal((store.TenantId, task.RunId.Value, task.ApprovalTaskId.Value, 2, (string?)null), (call.TenantId, call.RunId, call.TaskId, call.Recipients, call.ReasonCode));
    }

    /// <summary>An overdue task with no administrator is audited once with 0 recipients and NO_ADMINISTRATOR.</summary>
    [Fact]
    public async Task OverdueTask_WithoutAdministrator_IsAuditedOnce_AsNoAdministrator()
    {
        var audit = new RecordingAudit();
        var (sweep, store, _, clock) = Build(audit);
        var task = await OverdueAsync(store, clock);
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, await sweep.RunSweepAsync(CancellationToken.None));

        var call = Assert.Single(audit.Calls);
        Assert.Equal((task.ApprovalTaskId.Value, 0, (string?)"NO_ADMINISTRATOR"), (call.TaskId, call.Recipients, call.ReasonCode));
    }

    /// <summary>A throwing audit port never stops the sweep: both overdue tasks are escalated and both were attempted.</summary>
    [Fact]
    public async Task ThrowingAuditPort_DoesNotStopTheSweep()
    {
        var audit = new RecordingAudit(throws: true);
        var (sweep, store, resolver, clock) = Build(audit);
        await OverdueAsync(store, clock);
        await OverdueAsync(store, clock);
        resolver.RegisterAdministrators(store.TenantId, new ResolvedAssignee(new UserId(Guid.NewGuid()), "a@example.com", "A"));
        clock.Advance(TimeSpan.FromHours(1));

        Assert.Equal(2, await sweep.RunSweepAsync(CancellationToken.None));
        Assert.Equal(2, audit.Calls.Count);
    }
}
