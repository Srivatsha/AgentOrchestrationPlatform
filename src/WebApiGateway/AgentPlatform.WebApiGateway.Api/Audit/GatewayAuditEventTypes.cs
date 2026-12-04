// File: GatewayAuditEventTypes.cs
// The audit event types of the Web API Gateway's routes (build-platform-audit; threat note docs/architecture/threat-models/platform-audit.md). Each type
// is written by exactly the [Audited] action that declares it, once per request, Granted on success and Denied (4xx) or Error (5xx) with a fixed reason
// code otherwise. Every attribute list is CLOSED and holds ids, integers, flags, fixed codes and digests only: never a name, description, comment,
// decision reason, request body, secret, token, key value or vault path (T3, T9). Registered by the Platform API host (Program.cs).
//
// Categories: projects, identity, llm, secrets, artifacts, assets, runs, queues, catalog, workflows, approvals, auth.
// Required (fail-closed, written before the effect; a failure answers 503 and applies nothing): projects.member.added, identity.persona.assigned,
// llm.provider-key.set, llm.project-key.set, artifacts.artifact.downloaded, table.preview.read (its Granted record only; a file problem is a best-effort Error record). Everything else is best effort, written after the effect.

using AgentPlatform.Audit.Domain;

namespace AgentPlatform.WebApiGateway.Api.Audit;

/// <summary>The Gateway's audit event type names and their allow-lists.</summary>
public sealed class GatewayAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>A project was created.</summary>
    public const string ProjectCreated = "projects.project.created";

    /// <summary>A project was renamed or its description replaced.</summary>
    public const string ProjectUpdated = "projects.project.updated";

    /// <summary>A project was archived.</summary>
    public const string ProjectArchived = "projects.project.archived";

    /// <summary>A project was restored.</summary>
    public const string ProjectRestored = "projects.project.restored";

    /// <summary>A member was added to a project, or their persona on it changed (required).</summary>
    public const string MemberAdded = "projects.member.added";

    /// <summary>A member was removed from a project.</summary>
    public const string MemberRemoved = "projects.member.removed";

    /// <summary>A persona was assigned to a user (required).</summary>
    public const string PersonaAssigned = "identity.persona.assigned";

    /// <summary>A persona was revoked from a user.</summary>
    public const string PersonaRevoked = "identity.persona.revoked";

    /// <summary>A tenant LLM provider key was set or replaced (required; the value is never recorded).</summary>
    public const string ProviderKeySet = "llm.provider-key.set";

    /// <summary>A tenant LLM provider key was deleted.</summary>
    public const string ProviderKeyDeleted = "llm.provider-key.deleted";

    /// <summary>The tenant LLM provider key list was viewed (masked).</summary>
    public const string ProviderKeysViewed = "llm.provider-key.viewed";

    /// <summary>A project LLM provider key was set or replaced (required).</summary>
    public const string ProjectKeySet = "llm.project-key.set";

    /// <summary>A project LLM provider key was deleted.</summary>
    public const string ProjectKeyDeleted = "llm.project-key.deleted";

    /// <summary>A project's LLM provider key list was viewed (masked).</summary>
    public const string ProjectKeysViewed = "llm.project-key.viewed";

    /// <summary>A model route was created.</summary>
    public const string RouteCreated = "llm.route.created";

    /// <summary>A model route was replaced.</summary>
    public const string RouteUpdated = "llm.route.updated";

    /// <summary>A model route was deleted.</summary>
    public const string RouteDeleted = "llm.route.deleted";

    /// <summary>The tenant LLM settings were changed.</summary>
    public const string LlmSettingsUpdated = "llm.settings.updated";

    /// <summary>The secret-health view was read.</summary>
    public const string SecretHealthViewed = "secrets.health.viewed";

    /// <summary>An artifact's content was downloaded (required).</summary>
    public const string ArtifactDownloaded = "artifacts.artifact.downloaded";

    /// <summary>A sample file was read by the Studio table preview (build-tabular-file-reading T3b; Granted is required and written before any row is returned; attributes are sizes, counts and a file failure code only).</summary>
    public const string TablePreviewRead = "table.preview.read";

    /// <summary>The artifact retention setting was changed.</summary>
    public const string ArtifactSettingsUpdated = "artifacts.settings.updated";

    /// <summary>An asset was created or updated (the asset id; the name as a digest only when no id exists, PA-F09).</summary>
    public const string AssetUpserted = "assets.asset.upserted";

    /// <summary>An asset was deleted.</summary>
    public const string AssetDeleted = "assets.asset.deleted";

    /// <summary>A run was started.</summary>
    public const string RunStarted = "runs.run.started";

    /// <summary>A run was cancelled.</summary>
    public const string RunCancelled = "runs.run.cancelled";

    /// <summary>A run was started again.</summary>
    public const string RunRerun = "runs.run.rerun";

    /// <summary>A queue was created.</summary>
    public const string QueueCreated = "queues.queue.created";

    /// <summary>An item was added to a queue.</summary>
    public const string QueueItemAdded = "queues.item.added";

    /// <summary>A queue item was manually re-queued.</summary>
    public const string QueueItemRequeued = "queues.item.requeued";

    /// <summary>A work queue's items were exported as CSV (counts and filters only, never a value).</summary>
    public const string QueueItemsExported = "queues.items.exported";

    /// <summary>An agent was created.</summary>
    public const string AgentCreated = "catalog.agent.created";

    /// <summary>An agent draft was saved.</summary>
    public const string AgentDraftSaved = "catalog.agent.draft-saved";

    /// <summary>An agent version was published (maker-checker).</summary>
    public const string AgentPublished = "catalog.agent.published";

    /// <summary>An agent was archived.</summary>
    public const string AgentArchived = "catalog.agent.archived";

    /// <summary>An agent was renamed or its description edited.</summary>
    public const string AgentUpdated = "catalog.agent.updated";

    /// <summary>The tenant agent settings were changed (the tool-call maximums, or the delegation depth limit).</summary>
    public const string AgentSettingsUpdated = "catalog.agent.settings-updated";

    /// <summary>A published agent version was pinned as a delegate of a draft agent version (build-agents-as-tools; granted or refused with the rule's code).</summary>
    public const string AgentDelegateAdded = "catalog.agent.delegate-added";

    /// <summary>A delegate pin was removed from a draft agent version (build-agents-as-tools).</summary>
    public const string AgentDelegateRemoved = "catalog.agent.delegate-removed";

    /// <summary>The tenant setting "Require a second person" was changed (build-simple-approvals; the attribute is the new value, a flag).</summary>
    public const string ApprovalSettingsUpdated = "identity.approval-settings.updated";

    /// <summary>An agent was created from a template.</summary>
    public const string AgentTemplateUsed = "catalog.agent-template.used";

    /// <summary>A tool was created.</summary>
    public const string ToolCreated = "catalog.tool.created";

    /// <summary>A tool draft was saved.</summary>
    public const string ToolDraftSaved = "catalog.tool.draft-saved";

    /// <summary>A tool was archived.</summary>
    public const string ToolArchived = "catalog.tool.archived";

    /// <summary>A tool was unarchived.</summary>
    public const string ToolUnarchived = "catalog.tool.unarchived";

    /// <summary>A tool version was published (maker-checker).</summary>
    public const string ToolPublished = "catalog.tool.published";

    /// <summary>A connector definition was created.</summary>
    public const string DefinitionCreated = "catalog.connector-definition.created";

    /// <summary>A connector definition draft was saved.</summary>
    public const string DefinitionDraftSaved = "catalog.connector-definition.draft-saved";

    /// <summary>A connector definition was archived.</summary>
    public const string DefinitionArchived = "catalog.connector-definition.archived";

    /// <summary>A connector definition version was published (maker-checker).</summary>
    public const string DefinitionVersionPublished = "catalog.connector-definition.version-published";

    /// <summary>A connector definition version was deprecated.</summary>
    public const string DefinitionVersionDeprecated = "catalog.connector-definition.version-deprecated";

    /// <summary>A connector definition version was archived.</summary>
    public const string DefinitionVersionArchived = "catalog.connector-definition.version-archived";

    /// <summary>A connector definition was imported (variant openapi, postman or manifest).</summary>
    public const string DefinitionImported = "catalog.connector-definition.imported";

    /// <summary>An import-by-URL job's result was accepted as a definition.</summary>
    public const string DefinitionImportAccepted = "catalog.connector-definition.import-accepted";

    /// <summary>A connection was created (variant legacy or wizard).</summary>
    public const string ConnectionCreated = "catalog.connection.created";

    /// <summary>A connection was updated (variant legacy or wizard).</summary>
    public const string ConnectionUpdated = "catalog.connection.updated";

    /// <summary>A connection draft revision was saved (variant legacy, relational or data; the data variant adds definitionVersionId, action, key, keys and counts, never SQL or values).</summary>
    public const string ConnectionDraftSaved = "catalog.connection.draft-saved";

    /// <summary>A connection revision was activated (maker-checker).</summary>
    public const string ConnectionRevisionActivated = "catalog.connection.revision-activated";

    /// <summary>A connection draft was discarded.</summary>
    public const string ConnectionDraftDiscarded = "catalog.connection.draft-discarded";

    /// <summary>A connection was archived.</summary>
    public const string ConnectionArchived = "catalog.connection.archived";

    /// <summary>A Workflow Studio chat session was created.</summary>
    public const string ChatSessionCreated = "workflows.chat-session.created";

    /// <summary>A Workflow Studio chat session was shared with a user.</summary>
    public const string ChatSessionShared = "workflows.chat-session.shared";

    /// <summary>A user's access to a shared chat session was revoked.</summary>
    public const string ChatSessionShareRevoked = "workflows.chat-session.share-revoked";

    /// <summary>An approval task was resolved (approve or reject).</summary>
    public const string ApprovalResolved = "approvals.task.resolved";

    /// <summary>A development token was issued (Development only).</summary>
    public const string DevTokenIssued = "auth.dev-token.issued";

    /// <summary>A development tenant switch issued a token for another tenant (Development only).</summary>
    public const string TenantSwitched = "auth.tenant.switched";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        Def(ProjectCreated, "projects"),
        Def(ProjectUpdated, "projects"),
        Def(ProjectArchived, "projects"),
        Def(ProjectRestored, "projects"),
        Def(MemberAdded, "projects", Id("userId"), Id("personaRoleId")),
        Def(MemberRemoved, "projects", Id("userId")),
        Def(PersonaAssigned, "identity", Id("userId"), Id("personaRoleId")),
        Def(PersonaRevoked, "identity", Id("userId"), Id("personaRoleId")),
        Def(ProviderKeySet, "llm", Code("providerId", 64)),
        Def(ProviderKeyDeleted, "llm", Code("providerId", 64)),
        Def(ProviderKeysViewed, "llm"),
        Def(ProjectKeySet, "llm", Code("providerId", 64)),
        Def(ProjectKeyDeleted, "llm", Code("providerId", 64)),
        Def(ProjectKeysViewed, "llm"),
        Def(RouteCreated, "llm", Code("routeKind", 40)),
        Def(RouteUpdated, "llm", Code("routeKind", 40), Code("routeKey", 100)),
        Def(RouteDeleted, "llm", Code("routeKind", 40), Code("routeKey", 100)),
        Def(LlmSettingsUpdated, "llm"),
        Def(SecretHealthViewed, "secrets"),
        Def(ArtifactDownloaded, "artifacts", Id("artifactId")),
        Def(ArtifactSettingsUpdated, "artifacts"),
        Def(TablePreviewRead, "artifacts", AuditAttributeSpec.Integer("sizeBytes", loggable: true), Code("format", 10), AuditAttributeSpec.Integer("rowCount", loggable: true), AuditAttributeSpec.Integer("columnCount", loggable: true), AuditAttributeSpec.Integer("skippedCount", loggable: true), Code("errorCode", 40)),
        Def(AssetUpserted, "assets", AuditAttributeSpec.Identifier("assetId", loggable: true), AuditAttributeSpec.Digest("nameSha256", loggable: true), Flag("isSecret"), Flag("createOnly")),
        Def(AssetDeleted, "assets", AuditAttributeSpec.Identifier("assetId", loggable: true), AuditAttributeSpec.Digest("nameSha256", loggable: true)),
        Def(RunStarted, "runs"),
        Def(RunCancelled, "runs"),
        Def(RunRerun, "runs", Id("newRunId")),
        Def(QueueCreated, "queues", Id("queueId")),
        Def(QueueItemAdded, "queues", Id("queueId"), Id("itemId")),
        Def(QueueItemRequeued, "queues", Id("queueId"), Id("itemId")),
        Def(QueueItemsExported, "queues", Id("queueId"), AuditAttributeSpec.Integer("returned", loggable: true), AuditAttributeSpec.Integer("columns", loggable: true), Flag("truncated"), Flag("hasBatchFilter"), Code("filterStatus", 20), Code("filterCategory", 20)),
        Def(AgentCreated, "catalog", Id("agentId")),
        // build-capabilities-17a: a save that declares capabilities records how many and whether any needs a second person to publish (a count and a flag only: never connection ids, operation keys or asset names).
        // build-agents-as-tools: "delegateCount" is how many called agents a save pins (null pins keep the draft's, so only a save that sends a list sets it); ids of callees are never recorded here.
        Def(AgentDraftSaved, "catalog", Id("agentId"), AuditAttributeSpec.Integer("capabilityCount", loggable: true), Flag("capabilitiesNeedChecker"), AuditAttributeSpec.Integer("delegateCount", loggable: true)),
        Def(AgentDelegateAdded, "catalog", Id("agentVersionId"), Id("delegateVersionId")),
        Def(AgentDelegateRemoved, "catalog", Id("agentVersionId"), Id("delegateVersionId")),
        // build-simple-approvals: "selfApproved" is a flag, present (true) only on an approval or publish the maker gave to their own item because the tenant does not require a second person.
        Def(AgentPublished, "catalog", Id("agentVersionId"), Flag("selfApproved")),
        Def(ApprovalSettingsUpdated, "identity", Flag("requireSecondPerson")),
        Def(AgentArchived, "catalog", Id("agentId")),
        Def(AgentUpdated, "catalog", Id("agentId")),
        Def(AgentSettingsUpdated, "catalog"),
        Def(AgentTemplateUsed, "catalog", Code("templateId", 100), Id("agentId")),
        Def(ToolCreated, "catalog", Id("toolId")),
        Def(ToolDraftSaved, "catalog", Id("toolId")),
        Def(ToolArchived, "catalog", Id("toolId")),
        Def(ToolUnarchived, "catalog", Id("toolId")),
        Def(ToolPublished, "catalog", Id("toolVersionId"), Flag("selfApproved")),
        Def(DefinitionCreated, "catalog", Id("definitionId")),
        Def(DefinitionDraftSaved, "catalog", Id("definitionId")),
        Def(DefinitionArchived, "catalog", Id("definitionId")),
        Def(DefinitionVersionPublished, "catalog", Id("definitionVersionId"), Flag("selfApproved")),
        Def(DefinitionVersionDeprecated, "catalog", Id("definitionVersionId")),
        Def(DefinitionVersionArchived, "catalog", Id("definitionVersionId")),
        Def(DefinitionImported, "catalog", Code("variant", 20), Id("definitionId")),
        Def(DefinitionImportAccepted, "catalog", Id("jobId"), Id("definitionId")),
        Def(ConnectionCreated, "catalog", Code("variant", 20), Id("connectionId")),
        Def(ConnectionUpdated, "catalog", Code("variant", 20), Id("connectionId")),
        Def(ConnectionDraftSaved, "catalog", Code("variant", 20), Id("connectionId"), Id("revisionId"), Id("definitionVersionId"), Code("action", 20), Code("key", 64), Code("keys", 2000), AuditAttributeSpec.Integer("keyCount", loggable: true), AuditAttributeSpec.Integer("itemCount", loggable: true)),
        Def(ConnectionRevisionActivated, "catalog", Id("revisionId"), Flag("selfApproved")),
        Def(ConnectionDraftDiscarded, "catalog", Id("connectionId")),
        Def(ConnectionArchived, "catalog", Id("connectionId")),
        Def(ChatSessionCreated, "workflows", Id("sessionId")),
        Def(ChatSessionShared, "workflows", Id("sessionId"), Id("userId")),
        Def(ChatSessionShareRevoked, "workflows", Id("sessionId"), Id("userId")),
        Def(ApprovalResolved, "approvals", Id("taskId"), Code("decision", 20)),
        Def(DevTokenIssued, "auth", Id("userId"), Id("tenantId")),
        Def(TenantSwitched, "auth", Id("tenantId")),
    };

    /// <summary>Defines an event type.</summary>
    /// <param name="name">The event type.</param>
    /// <param name="category">The category.</param>
    /// <param name="attributes">The closed attribute allow-list.</param>
    /// <returns>The definition.</returns>
    internal static AuditEventTypeDefinition Def(string name, string category, params AuditAttributeSpec[] attributes) => AuditEventTypeDefinition.Of(name, category, attributes);

    /// <summary>A loggable id attribute.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The spec.</returns>
    internal static AuditAttributeSpec Id(string name) => AuditAttributeSpec.Identifier(name, loggable: true);

    /// <summary>A loggable fixed-vocabulary code attribute (identifier-safe text).</summary>
    /// <param name="name">The name.</param>
    /// <param name="maxLength">The maximum length.</param>
    /// <returns>The spec.</returns>
    internal static AuditAttributeSpec Code(string name, int maxLength) => AuditAttributeSpec.Text(name, maxLength, loggable: true);

    /// <summary>A loggable flag attribute.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The spec.</returns>
    internal static AuditAttributeSpec Flag(string name) => AuditAttributeSpec.Flag(name, loggable: true);
}
