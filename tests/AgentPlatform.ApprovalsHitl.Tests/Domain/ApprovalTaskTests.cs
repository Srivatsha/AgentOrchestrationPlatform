// File: ApprovalTaskTests.cs
// Unit tests for ApprovalTask's own state-transition rules - Create's SLA-deadline computation,
// Resolve's Pending-only guard, and IsSlaBreached's wall-clock comparison. These exercise the
// in-memory representation directly (see ApprovalTask.cs's header for why this is NOT the
// mechanism that closes the real double-resolve race - that's EfApprovalTaskStore's atomic
// conditional UPDATE, covered by the real-database concurrency tests in Integration/).

namespace AgentPlatform.ApprovalsHitl.Tests.Domain;

using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using Xunit;

/// <summary>Tests for <see cref="ApprovalTask"/>.</summary>
public sealed class ApprovalTaskTests
{
    private static readonly RunId SampleRunId = new(Guid.NewGuid());
    private static readonly AssigneeRule SampleRule = AssigneeRule.Role("Approver");

    /// <summary>Create computes SlaDeadline as now + the given window, and starts Pending.</summary>
    [Fact]
    public void Create_ComputesSlaDeadlineFromWindow_AndStartsPending()
    {
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var task = ApprovalTask.Create(SampleRunId, "approve-spend", SampleRule, TimeSpan.FromHours(4), now);

        Assert.Equal(ApprovalTaskStatus.Pending, task.Status);
        Assert.Equal(now.AddHours(4), task.SlaDeadline);
        Assert.Equal(now, task.CreatedAt);
    }

    /// <summary>Resolve transitions a Pending task to Resolved and records every field.</summary>
    [Fact]
    public void Resolve_OnPendingTask_RecordsDecisionAndTransitionsToResolved()
    {
        var now = DateTimeOffset.UtcNow;
        var task = ApprovalTask.Create(SampleRunId, "approve-spend", SampleRule, TimeSpan.FromHours(1), now);
        var resolver = new UserId(Guid.NewGuid());

        task.Resolve(ApprovalDecision.Approved, resolver, "looks good", now.AddMinutes(5));

        Assert.Equal(ApprovalTaskStatus.Resolved, task.Status);
        Assert.Equal(ApprovalDecision.Approved, task.Decision);
        Assert.Equal(resolver, task.ResolvedBy);
        Assert.Equal("looks good", task.Comment);
    }

    /// <summary>Resolve on an already-Resolved task throws - the in-memory expression of the same guard the real conditional UPDATE enforces at the database.</summary>
    [Fact]
    public void Resolve_OnAlreadyResolvedTask_Throws()
    {
        var now = DateTimeOffset.UtcNow;
        var task = ApprovalTask.Create(SampleRunId, "approve-spend", SampleRule, TimeSpan.FromHours(1), now);
        task.Resolve(ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null, now);

        Assert.Throws<TaskAlreadyResolvedException>(() => task.Resolve(ApprovalDecision.Rejected, new UserId(Guid.NewGuid()), null, now));
    }

    /// <summary>A Pending task is breached once "now" reaches or passes its deadline, not before.</summary>
    [Fact]
    public void IsSlaBreached_TrueOnlyAtOrAfterDeadline()
    {
        var now = DateTimeOffset.UtcNow;
        var task = ApprovalTask.Create(SampleRunId, "approve-spend", SampleRule, TimeSpan.FromHours(1), now);

        Assert.False(task.IsSlaBreached(now.AddMinutes(59)));
        Assert.True(task.IsSlaBreached(now.AddHours(1)));
        Assert.True(task.IsSlaBreached(now.AddHours(2)));
    }

    /// <summary>A Resolved task is never reported as breached, regardless of how far past its deadline "now" is.</summary>
    [Fact]
    public void IsSlaBreached_FalseOnceResolved_EvenPastDeadline()
    {
        var now = DateTimeOffset.UtcNow;
        var task = ApprovalTask.Create(SampleRunId, "approve-spend", SampleRule, TimeSpan.FromMinutes(1), now);
        task.Resolve(ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null, now);

        Assert.False(task.IsSlaBreached(now.AddDays(1)));
    }
}
