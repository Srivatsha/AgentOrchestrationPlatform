// File: ApprovalsHitlOptions.cs
// Configuration for the two policy decisions this component's own SKILL.md/spec leaves to the
// deploying environment rather than fixing in code: which tenancy.Roles.Name holds "override"
// resolve permission (Security checklist: "or a role with override permission"), and which role
// SLA breaches escalate to (Deliverables: "reassign or notify a manager"). Bound from
// configuration at the composition root, exactly like WorkflowRunTriggerOptions in
// build-workflow-registry.

namespace AgentPlatform.ApprovalsHitl.Application.Options;

/// <summary>Environment-configurable policy for this component.</summary>
public sealed class ApprovalsHitlOptions
{
    /// <summary>The configuration section this binds from.</summary>
    public const string SectionName = "ApprovalsHitl";

    /// <summary>
    /// The <c>tenancy.Roles.Name</c> whose holders may resolve any Pending task in their tenant,
    /// regardless of the task's own <c>AssigneeRule</c> - the Security checklist's "role with
    /// override permission." Defaults to the seeded "Admin" role
    /// (data-model-specification.md §4.0's <c>tenancy.Roles</c> seed rows).
    /// </summary>
    public string OverrideRoleName { get; set; } = "Admin";

    /// <summary>
    /// The <c>tenancy.Roles.Name</c> an SLA breach escalates to when the sweep finds a breached,
    /// unescalated Pending task. Defaults to the seeded "Admin" role for the same reason.
    /// </summary>
    public string EscalationRoleName { get; set; } = "Admin";
}
