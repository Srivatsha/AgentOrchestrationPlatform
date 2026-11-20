// File: PlatformHostAudit.cs
// The Platform API host's own audit pieces for its background services (build-platform-audit; threat note section 6, T10):
//   * PlatformHostAuditEventTypes: workflows.trigger.fired (the trigger-scheduler service principal started a run, or was refused: typed TenantId,
//     WorkflowId, RunId; attribute triggerId) and the Approvals event types (approvals.*), registered here with the Registry's.
//   * ApprovalEscalationAuditAdapter: IApprovalEscalationAudit over the shared audit writer. The SLA sweep runs outside a request under a SQL lease, so the
//     caller is the SYSTEM principal of this process (ClientId system:platform-api). Best effort: a failure is logged by exception type and never stops the
//     sweep. Ids and counts only.

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;

namespace AgentPlatform.PlatformApi;

/// <summary>The host's own event types.</summary>
public sealed class PlatformHostAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The workflows category.</summary>
    public const string WorkflowsCategory = "workflows";

    /// <summary>A trigger fire started a run, or was refused.</summary>
    public const string TriggerFired = "workflows.trigger.fired";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(TriggerFired, WorkflowsCategory, AuditAttributeSpec.Identifier("triggerId", loggable: true)),
    };
}

/// <summary>Writes SLA escalations through the shared audit writer as the system principal.</summary>
public sealed class ApprovalEscalationAuditAdapter : IApprovalEscalationAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly ILogger<ApprovalEscalationAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the system caller context.</param>
    /// <param name="logger">Logs a failed write (exception type only).</param>
    public ApprovalEscalationAuditAdapter(IAuditWriter writer, AuditCallerContextBuilder contexts, ILogger<ApprovalEscalationAuditAdapter> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: build approvals.task.escalated (Granted with the recipient count, or Denied with the reason), with the system caller; append;
    /// a failure is logged by exception type and swallowed.</remarks>
    public async Task RecordEscalationAsync(Guid tenantId, Guid runId, Guid taskId, int recipients, string? reasonCode, CancellationToken cancellationToken)
    {
        try
        {
            await _writer.AppendAsync(
                new AuditEvent
                {
                    Category = AgentPlatform.ApprovalsHitl.Api.Audit.ApprovalsAuditEventTypes.Category,
                    EventType = AgentPlatform.ApprovalsHitl.Api.Audit.ApprovalsAuditEventTypes.TaskEscalated,
                    Outcome = reasonCode is null ? AuditOutcome.Granted : AuditOutcome.Denied,
                    ReasonCode = reasonCode,
                    TenantId = tenantId,
                    RunId = runId,
                    Caller = _contexts.ForSystem() with { TenantId = tenantId },
                    Attributes = new Dictionary<string, object?> { ["taskId"] = taskId, ["recipients"] = recipients },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The escalation audit event could not be written ({FailureType}); the sweep continues.", ex.GetType().Name);
        }
    }
}
