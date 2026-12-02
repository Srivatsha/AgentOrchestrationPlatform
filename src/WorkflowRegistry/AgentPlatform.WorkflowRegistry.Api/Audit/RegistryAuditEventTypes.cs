// File: RegistryAuditEventTypes.cs
// The audit event types of the Workflow Registry's routes (build-platform-audit; threat note docs/architecture/threat-models/platform-audit.md).
// Category "workflows". Each is written once per request by the audited-endpoint pipeline, Granted on success and Denied or Error with a fixed reason
// otherwise (PROJECT_NOT_ACCESSIBLE for a workflow in a project the caller cannot reach, answered with the same 404; MAKER_CHECKER and the other
// promotion refusals from the problem code). Typed columns: WorkflowId, WorkflowVersionId (from the route's versionId) and ProjectId. Attributes are
// closed lists of ids, flags and fixed codes; never a workflow name, description, graph or trigger secret.
// registry.PromotionHistory stays the domain history of promotions (dual write, threat note T11); audit.AuditEvents is the audit authority.

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.WorkflowRegistry.Api.Audit;

/// <summary>The Registry's audit event type names and their allow-lists.</summary>
public sealed class RegistryAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "workflows";

    /// <summary>A workflow was created.</summary>
    public const string WorkflowCreated = "workflows.workflow.created";

    /// <summary>A workflow's name or description was changed.</summary>
    public const string WorkflowUpdated = "workflows.workflow.updated";

    /// <summary>A workflow was deleted.</summary>
    public const string WorkflowDeleted = "workflows.workflow.deleted";

    /// <summary>A draft version was saved.</summary>
    public const string VersionSaved = "workflows.version.draft-saved";

    /// <summary>An earlier version was restored as the new draft.</summary>
    public const string VersionRestored = "workflows.version.restored";

    /// <summary>A version was promoted to an environment (the approver's decision; maker-checker).</summary>
    public const string VersionPromoted = "workflows.version.promoted";

    /// <summary>An environment was rolled back to an earlier version.</summary>
    public const string WorkflowRolledBack = "workflows.workflow.rolled-back";

    // Trigger create, update, enable, disable and delete are audited as triggers.trigger.* (TriggerAuditEventTypes; build-queue-consumer): the route
    // writes the row itself in the same transaction as the change, so the former workflows.trigger.created and workflows.trigger.enabled-changed are retired.

    /// <summary>A webhook trigger was called (shared-secret caller; Denied when the secret or trigger is refused).</summary>
    public const string WebhookFired = "workflows.trigger.webhook-fired";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Def(WorkflowCreated),
        Def(WorkflowUpdated),
        Def(WorkflowDeleted),
        Def(VersionSaved),
        Def(VersionRestored),
        // build-simple-approvals: "selfApproved" is a flag, present (true) only on a promotion or rollback the author gave to their own version because the tenant does not require a second person.
        Def(VersionPromoted, AuditAttributeSpec.Text("environment", 20, loggable: true), AuditAttributeSpec.Flag("selfApproved", loggable: true)),
        Def(WorkflowRolledBack, AuditAttributeSpec.Text("environment", 20, loggable: true), AuditAttributeSpec.Flag("selfApproved", loggable: true)),
        Def(WebhookFired, AuditAttributeSpec.Identifier("triggerId", loggable: true), AuditAttributeSpec.Flag("fired", loggable: true)),
    };

    /// <summary>Records the target environment of a promotion or rollback as a fixed code: letters only, at most 20, otherwise "invalid".</summary>
    /// <param name="http">The request.</param>
    /// <param name="environment">The caller-supplied environment name.</param>
    public static void RecordEnvironment(Microsoft.AspNetCore.Http.HttpContext http, string? environment) =>
        AgentPlatform.Audit.AspNetCore.EndpointAuditHttpExtensions.AuditFacts(http).Set(
            "environment",
            !string.IsNullOrEmpty(environment) && environment.Length <= 20 && environment.All(char.IsAsciiLetter) ? environment : "invalid");

    /// <summary>Defines a workflows event type with its closed attribute list.</summary>
    private static AuditEventTypeDefinition Def(string name, params AuditAttributeSpec[] attributes) => AuditEventTypeDefinition.Of(name, Category, attributes);
}
