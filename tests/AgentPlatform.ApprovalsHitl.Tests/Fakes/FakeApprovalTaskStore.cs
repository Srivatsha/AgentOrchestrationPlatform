// File: FakeApprovalTaskStore.cs
// An in-memory IApprovalTaskStore double used ONLY by Application-layer unit tests
// (ApprovalTaskServiceTests, SlaMonitorSweepServiceTests) that exercise orchestration logic in
// isolation from EF Core/SQL Server. Its TryResolveAsync deliberately implements the SAME
// conditional-update semantics as EfApprovalTaskStore (a lock-guarded check-then-flip, atomic from
// every caller's point of view under this process's own lock) so unit tests that assert on
// ApprovalTaskService's handling of AlreadyResolved/NotFound outcomes remain meaningful - but this
// class is NEVER used to prove the real concurrency race itself: that guarantee depends on SQL
// Server's own row-level locking under a real ExecuteUpdateAsync statement, which only
// Integration/ConcurrentResolveIntegrationTests.cs (against the real database) can actually prove.

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>In-memory <see cref="IApprovalTaskStore"/> double for Application-layer unit tests.</summary>
public sealed class FakeApprovalTaskStore : IApprovalTaskStore
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, ApprovalTask> _tasks = new();
    private readonly HashSet<Guid> _escalated = new();

    /// <summary>The tenant every seeded run belongs to, returned by <see cref="GetOwningTenantIdAsync"/>.</summary>
    public Guid TenantId { get; set; } = Guid.NewGuid();

    /// <inheritdoc />
    public Task<int> CancelPendingForRunAsync(RunId runId, DateTimeOffset cancelledAt)
    {
        lock (_lock)
        {
            var closed = 0;
            foreach (var task in _tasks.Values.Where(t => t.RunId == runId && t.Status == ApprovalTaskStatus.Pending))
            {
                task.Cancel(cancelledAt);
                closed++;
            }

            return Task.FromResult(closed);
        }
    }

    /// <inheritdoc />
    public Task<ApprovalTask?> FindPendingForNodeAsync(RunId runId, string nodeId)
    {
        lock (_lock)
        {
            return Task.FromResult(_tasks.Values.FirstOrDefault(t => t.RunId == runId && t.NodeId == nodeId && t.Status == ApprovalTaskStatus.Pending));
        }
    }

    /// <inheritdoc />
    public Task InsertAsync(ApprovalTask task)
    {
        lock (_lock)
        {
            _tasks[task.ApprovalTaskId.Value] = task;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<ApprovalTask?> FindByIdAsync(ApprovalTaskId taskId)
    {
        lock (_lock)
        {
            _tasks.TryGetValue(taskId.Value, out var task);
            return Task.FromResult(task);
        }
    }

    /// <inheritdoc />
    public Task<ApprovalResolutionOutcome> TryResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment, DateTimeOffset resolvedAt)
    {
        lock (_lock)
        {
            if (!_tasks.TryGetValue(taskId.Value, out var task))
            {
                return Task.FromResult(ApprovalResolutionOutcome.NotFound);
            }

            if (task.Status != ApprovalTaskStatus.Pending)
            {
                return Task.FromResult(ApprovalResolutionOutcome.AlreadyResolved);
            }

            task.Resolve(decision, resolver, comment, resolvedAt);
            return Task.FromResult(ApprovalResolutionOutcome.Resolved);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ApprovalTask>> GetBreachedUnescalatedPendingTasksAsync(DateTimeOffset asOf)
    {
        lock (_lock)
        {
            var breached = _tasks.Values
                .Where(t => t.IsSlaBreached(asOf) && !_escalated.Contains(t.ApprovalTaskId.Value))
                .ToList();
            return Task.FromResult<IReadOnlyList<ApprovalTask>>(breached);
        }
    }

    /// <inheritdoc />
    public Task<Guid> GetOwningTenantIdAsync(RunId runId) => Task.FromResult(TenantId);

    /// <summary>The project every seeded run's workflow belongs to (null = no project), returned by <see cref="GetProjectIdAsync"/>.</summary>
    public Guid? ProjectId { get; set; }

    /// <inheritdoc />
    public Task<Guid?> GetProjectIdAsync(RunId runId) => Task.FromResult(ProjectId);

    /// <inheritdoc />
    public Task<RunProjectLookup> GetProjectIdForTenantAsync(RunId runId, Guid tenantId) =>
        Task.FromResult(ProjectLookupFails ? RunProjectLookup.NotFound
            : ProjectId is { } p ? RunProjectLookup.InProject(p) : RunProjectLookup.NoProject);

    /// <summary>When true the explicit-tenant project lookup reports NotFound (models an unresolvable run).</summary>
    public bool ProjectLookupFails { get; set; }

    /// <summary>Whether every run belongs to the acting tenant (default true); tests set false to model a foreign or missing run.</summary>
    public bool RunsBelongToActingTenant { get; set; } = true;

    /// <inheritdoc />
    public Task<bool> RunBelongsToActingTenantAsync(RunId runId) => Task.FromResult(RunsBelongToActingTenant);

    /// <summary>Test hook: marks a task as already escalated, so it is excluded from a future <see cref="GetBreachedUnescalatedPendingTasksAsync"/> call.</summary>
    /// <param name="taskId">The task to mark escalated.</param>
    public void MarkEscalated(ApprovalTaskId taskId)
    {
        lock (_lock)
        {
            _escalated.Add(taskId.Value);
        }
    }
}
