// File: ApprovalsAuditEventTypes.cs
// The audit event types of the Approvals routes and the SLA escalation sweep (build-platform-audit; threat note
// docs/architecture/threat-models/platform-audit.md). Category "approvals". Attributes are closed lists of ids and fixed codes: never a comment, an
// assignee rule's text or a person's name (T3, T9).
//   approvals.task.assigned          the Runner (service principal, from its activity) raised a task: typed RunId, attribute taskId. A replayed activity
//                                    that calls the route again writes a second row for the same task id (the route is idempotent per run and node;
//                                    documented in docs/audit.md, threat note T10).
//   approvals.task.resolved          a person approved or rejected: attributes taskId and decision (the enum name). Shared, identical, with the Gateway's
//                                    /api/v1/approvals route.
//   approvals.task.cancelled-for-run the Runner closed a cancelled run's open tasks: typed RunId.
//   approvals.task.escalated         the SLA sweep (system principal) escalated an overdue task: attributes taskId and recipients (how many administrators were notified).

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.ApprovalsHitl.Api.Audit;

/// <summary>The Approvals audit event type names and their allow-lists.</summary>
public sealed class ApprovalsAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "approvals";

    /// <summary>A task was raised for an approval node.</summary>
    public const string TaskAssigned = "approvals.task.assigned";

    /// <summary>A task was resolved.</summary>
    public const string TaskResolved = "approvals.task.resolved";

    /// <summary>A cancelled run's tasks were closed.</summary>
    public const string TasksCancelledForRun = "approvals.task.cancelled-for-run";

    /// <summary>An overdue task was escalated by the SLA sweep.</summary>
    public const string TaskEscalated = "approvals.task.escalated";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(TaskAssigned, Category, AuditAttributeSpec.Identifier("taskId", loggable: true)),
        AuditEventTypeDefinition.Of(TaskResolved, Category, AuditAttributeSpec.Identifier("taskId", loggable: true), AuditAttributeSpec.Text("decision", 20, loggable: true)),
        AuditEventTypeDefinition.Of(TasksCancelledForRun, Category, AuditAttributeSpec.Integer("closed", loggable: true)),
        AuditEventTypeDefinition.Of(TaskEscalated, Category, AuditAttributeSpec.Identifier("taskId", loggable: true), AuditAttributeSpec.Integer("recipients", loggable: true)),
    };
}
