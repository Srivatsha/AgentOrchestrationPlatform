// File: SlaMonitorSweepService.cs
// The concrete ISlaMonitor. Deliberately takes TimeProvider by injection (never
// DateTimeOffset.UtcNow directly) so this chunk's own Definition of Done item - "SLA monitor
// tested with a fake clock, not real elapsed time" - is satisfiable with zero wall-clock waiting:
// a test constructs this against a fake clock, advances it past a seeded task's SlaDeadline, and
// asserts RunSweepAsync escalates it - see SlaMonitorSweepServiceTests.cs.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;

/// <summary>The concrete <see cref="ISlaMonitor"/>.</summary>
public sealed class SlaMonitorSweepService : ISlaMonitor
{
    private readonly IApprovalTaskStore _taskStore;
    private readonly ISlaEscalationStore _escalationStore;
    private readonly IAssigneeResolutionService _assigneeResolver;
    private readonly INotificationDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SlaMonitorSweepService> _logger;

    /// <summary>Creates the sweep service.</summary>
    /// <param name="taskStore">Persistence port used to find breached, unescalated tasks and to resolve each one's owning tenant.</param>
    /// <param name="escalationStore">Persistence port for recording escalation rows.</param>
    /// <param name="assigneeResolver">Resolves the tenant administrators (personas.manage holders) to concrete recipients.</param>
    /// <param name="dispatcher">Notifies the resolved escalation recipients.</param>
    /// <param name="timeProvider">Source of the current time - the fake-clock seam this chunk's Definition of Done depends on.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="audit">Records each escalation in the platform audit trail (build-platform-audit); optional, so unit tests and hosts without the audit component still run.</param>
    public SlaMonitorSweepService(
        IApprovalTaskStore taskStore,
        ISlaEscalationStore escalationStore,
        IAssigneeResolutionService assigneeResolver,
        INotificationDispatcher dispatcher,
        TimeProvider timeProvider,
        ILogger<SlaMonitorSweepService> logger,
        IApprovalEscalationAudit? audit = null)
    {
        _taskStore = taskStore;
        _escalationStore = escalationStore;
        _assigneeResolver = assigneeResolver;
        _dispatcher = dispatcher;
        _timeProvider = timeProvider;
        _logger = logger;
        _audit = audit;
    }

    private readonly IApprovalEscalationAudit? _audit;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the current time from the injected TimeProvider (never UtcNow directly).
    /// 2. Ask the store for every still-Pending, not-yet-escalated task whose SlaDeadline has
    ///    passed as of that time - a task resolved between sweeps is automatically excluded here
    ///    because it is no longer Pending, which is the whole "cancel pending escalation
    ///    notifications on resolution" Deliverable, satisfied by construction rather than a
    ///    separate cancellation call (see ISlaEscalationStore.cs's header).
    /// 3. For each breached task, resolve its owning tenant, resolve that tenant's administrators
    ///    (personas.manage holders; no role is matched by name), record one SlaEscalations row per resolved recipient, and
    ///    dispatch a real notification about the escalation - "notify a manager," per the
    ///    Deliverables' "(reassign or notify a manager)" choice.
    /// 4. A failure escalating one task is logged and does not abort the sweep for the rest -
    ///    the same fault-isolation principle TriggerSchedulerService applies per-trigger in
    ///    build-workflow-registry.
    /// 5. Record each escalation (and each "no administrator" refusal) through the optional audit port (build-platform-audit).
    /// 6. Return how many tasks were escalated.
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
                var recipients = await _assigneeResolver.ResolveTenantAdministratorsAsync(tenantId, cancellationToken).ConfigureAwait(false);

                if (recipients.Count == 0)
                {
                    _logger.LogWarning("SLA breach on approval task {ApprovalTaskId} could not be escalated: no tenant administrator (personas.manage) exists in tenant {TenantId}.", task.ApprovalTaskId, tenantId);
                    await RecordAsync(tenantId, task, 0, "NO_ADMINISTRATOR", cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var reason = $"SLA deadline {task.SlaDeadline:O} passed for node '{task.NodeId}' on run {task.RunId}.";
                foreach (var recipient in recipients)
                {
                    await _escalationStore.RecordAsync(task.ApprovalTaskId, recipient.UserId, now, reason).ConfigureAwait(false);
                }

                await _dispatcher.DispatchAsync(task, tenantId, cancellationToken).ConfigureAwait(false);
                escalatedCount++;
                await RecordAsync(tenantId, task, recipients.Count, null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to escalate breached approval task {ApprovalTaskId}; will be retried on the next sweep.", task.ApprovalTaskId);
            }
        }

        return escalatedCount;
    }

    /// <summary>Records one escalation outcome through the audit port, when one is registered; a failure is logged and never stops the sweep.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="task">The task.</param>
    /// <param name="recipients">How many administrators were notified.</param>
    /// <param name="reasonCode">Null when escalated, otherwise the fixed refusal code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task RecordAsync(Guid tenantId, AgentPlatform.ApprovalsHitl.Domain.Entities.ApprovalTask task, int recipients, string? reasonCode, CancellationToken cancellationToken)
    {
        if (_audit is null)
        {
            return;
        }

        try
        {
            await _audit.RecordEscalationAsync(tenantId, task.RunId.Value, task.ApprovalTaskId.Value, recipients, reasonCode, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The escalation of approval task {ApprovalTaskId} could not be audited ({FailureType}).", task.ApprovalTaskId, ex.GetType().Name);
        }
    }
}
