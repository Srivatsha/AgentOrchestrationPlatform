// File: SlaMonitorSweepService.cs
// The concrete ISlaMonitor. Deliberately takes TimeProvider by injection (never
// DateTimeOffset.UtcNow directly) so this chunk's own Definition of Done item - "SLA monitor
// tested with a fake clock, not real elapsed time" - is satisfiable with zero wall-clock waiting:
// a test constructs this against a fake clock, advances it past a seeded task's SlaDeadline, and
// asserts RunSweepAsync escalates it - see SlaMonitorSweepServiceTests.cs.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Options;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>The concrete <see cref="ISlaMonitor"/>.</summary>
public sealed class SlaMonitorSweepService : ISlaMonitor
{
    private readonly IApprovalTaskStore _taskStore;
    private readonly ISlaEscalationStore _escalationStore;
    private readonly IAssigneeResolutionService _assigneeResolver;
    private readonly INotificationDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ApprovalsHitlOptions _options;
    private readonly ILogger<SlaMonitorSweepService> _logger;

    /// <summary>Creates the sweep service.</summary>
    /// <param name="taskStore">Persistence port used to find breached, unescalated tasks and to resolve each one's owning tenant.</param>
    /// <param name="escalationStore">Persistence port for recording escalation rows.</param>
    /// <param name="assigneeResolver">Resolves the configured escalation role to concrete recipients.</param>
    /// <param name="dispatcher">Notifies the resolved escalation recipients.</param>
    /// <param name="timeProvider">Source of the current time - the fake-clock seam this chunk's Definition of Done depends on.</param>
    /// <param name="options">Configured escalation role.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public SlaMonitorSweepService(
        IApprovalTaskStore taskStore,
        ISlaEscalationStore escalationStore,
        IAssigneeResolutionService assigneeResolver,
        INotificationDispatcher dispatcher,
        TimeProvider timeProvider,
        IOptions<ApprovalsHitlOptions> options,
        ILogger<SlaMonitorSweepService> logger)
    {
        _taskStore = taskStore;
        _escalationStore = escalationStore;
        _assigneeResolver = assigneeResolver;
        _dispatcher = dispatcher;
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the current time from the injected TimeProvider (never UtcNow directly).
    /// 2. Ask the store for every still-Pending, not-yet-escalated task whose SlaDeadline has
    ///    passed as of that time - a task resolved between sweeps is automatically excluded here
    ///    because it is no longer Pending, which is the whole "cancel pending escalation
    ///    notifications on resolution" Deliverable, satisfied by construction rather than a
    ///    separate cancellation call (see ISlaEscalationStore.cs's header).
    /// 3. For each breached task, resolve its owning tenant, resolve the configured escalation
    ///    role within that tenant, record one SlaEscalations row per resolved recipient, and
    ///    dispatch a real notification about the escalation - "notify a manager," per the
    ///    Deliverables' "(reassign or notify a manager)" choice.
    /// 4. A failure escalating one task is logged and does not abort the sweep for the rest -
    ///    the same fault-isolation principle TriggerSchedulerService applies per-trigger in
    ///    build-workflow-registry.
    /// 5. Return how many tasks were escalated.
    /// </remarks>
    public async Task<int> RunSweepAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var breached = await _taskStore.GetBreachedUnescalatedPendingTasksAsync(now).ConfigureAwait(false);

        var escalatedCount = 0;
        foreach (var task in breached)
        {
            try
            {
                var tenantId = await _taskStore.GetOwningTenantIdAsync(task.RunId).ConfigureAwait(false);
                var escalationRule = AssigneeRule.Role(_options.EscalationRoleName);
                var recipients = await _assigneeResolver.ResolveAsync(escalationRule, tenantId, cancellationToken).ConfigureAwait(false);

                if (recipients.Count == 0)
                {
                    _logger.LogWarning("SLA breach on approval task {ApprovalTaskId} could not be escalated: no user holds role '{Role}' in tenant {TenantId}.", task.ApprovalTaskId, _options.EscalationRoleName, tenantId);
                    continue;
                }

                var reason = $"SLA deadline {task.SlaDeadline:O} passed for node '{task.NodeId}' on run {task.RunId}.";
                foreach (var recipient in recipients)
                {
                    await _escalationStore.RecordAsync(task.ApprovalTaskId, recipient.UserId, now, reason).ConfigureAwait(false);
                }

                await _dispatcher.DispatchAsync(task, tenantId, cancellationToken).ConfigureAwait(false);
                escalatedCount++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to escalate breached approval task {ApprovalTaskId}; will be retried on the next sweep.", task.ApprovalTaskId);
            }
        }

        return escalatedCount;
    }
}
