// File: CatalogModels.cs
// The catalog's data shapes: requests, drafts, summaries and version definitions. Only the shapes named
// in spec section 21 are fixed there (AgentVersionDefinition, AgentSummary, CreateAgentRequest,
// AgentDraft, ToolVersionDefinition, ToolSummary, CreateToolRequest, ToolDraft); their members are
// defined here. AgentDetail and ToolDetail are additions (a Library page needs one agent or tool with
// its versions), flagged in the completion report.
//
// No type here can carry a credential VALUE: a tool version holds a credential target type and scope
// name only. Nothing here carries a tenant id that came from a client; the tenant is always the
// validated caller's.

using AgentPlatform.AgentCatalog.Domain.Enums;

namespace AgentPlatform.AgentCatalog.Application.Models;

/// <summary>Creates an agent. The owner is the validated caller, never a request field.</summary>
/// <param name="ProjectId">The project the agent belongs to, or null for tenant-wide.</param>
/// <param name="Name">Display name, 1 to 200 characters.</param>
/// <param name="Description">Optional description, up to 1000 characters.</param>
public sealed record CreateAgentRequest(Guid? ProjectId, string Name, string? Description);

/// <summary>The editable content of an agent version.</summary>
/// <param name="SystemInstructions">The system prompt.</param>
/// <param name="ModelAlias">A configured logical alias, or null for the tenant's default route.</param>
/// <param name="MaxIterations">Upper bound on reasoning-loop iterations.</param>
/// <param name="MaxContextTokens">Upper bound on context size.</param>
/// <param name="ToolVersionIds">The exact tool versions this agent version may call (its allow-list).</param>
/// <param name="MaxToolCallsPerResponse">Most tool calls the model may make in one response (1 to 64, at most the tenant maximum).
/// Null means the platform default, lowered to the tenant maximum when that is lower. Amended 2026-11-12.</param>
/// <param name="MaxToolCallsPerNode">Most tool calls one agent.invoke node may make in total (1 to 1000, at least the per-response cap, at most the tenant maximum).
/// Null means the platform default, lowered to the tenant maximum when that is lower. Amended 2026-11-12.</param>
/// <param name="InputSchemaJson">Optional JSON Schema (as opaque JSON text) of the agent's input; null means a schema-less agent that takes { text } (ADR 0002).</param>
/// <param name="OutputSchemaJson">Optional JSON Schema (as opaque JSON text) of the output envelope's result member; null means { text } (ADR 0002).</param>
/// <param name="ToolResultWindow">How many of the newest tool results a run of this version keeps in full (0 to 50; 0 keeps all); null means the tenant default, then the platform default of 3 (build-agent-execution-performance).</param>
/// <param name="Capabilities">The capabilities this draft declares (build-capabilities-17a; replaces the draft's declarations on save); null means none.</param>
/// <param name="Kind">The kind of the version (ref.AgentKinds; only an available one with a runtime may be saved). Null keeps the draft's kind (a new draft starts as Reasoning). Build-agents-as-tools.</param>
/// <param name="DelegateVersionIds">The published agent versions this draft may call (build-agents-as-tools). Null KEEPS the draft's current pins (so a client that does not know about delegates never wipes them); a list, even an empty one, replaces them.</param>
public sealed record AgentDraft(
    string SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    IReadOnlyList<Guid> ToolVersionIds,
    int? MaxToolCallsPerResponse = null,
    int? MaxToolCallsPerNode = null,
    string? InputSchemaJson = null,
    string? OutputSchemaJson = null,
    int? ToolResultWindow = null,
    IReadOnlyList<CapabilityDeclaration>? Capabilities = null,
    string? Kind = null,
    IReadOnlyList<Guid>? DelegateVersionIds = null);

/// <summary>One agent in a list.</summary>
/// <remarks>Kind and DelegateCount (build-agents-as-tools 17.1b-2) are those of the agent's LATEST version (highest number, draft or published): its ref.AgentKinds code and how many
/// agent versions it pins as delegates. Kind is null for an agent with no version. The API sets DelegateCount to 0 for a caller who cannot reach the agent's project (pins are project data).</remarks>
public sealed record AgentSummary(
    Guid AgentId,
    Guid? ProjectId,
    string Name,
    string? Description,
    Guid OwnerUserId,
    DateTime CreatedAt,
    int? LatestVersionNumber,
    Guid? DraftVersionId,
    Guid? LatestPublishedVersionId,
    int? LatestPublishedVersionNumber,
    string? ProjectName = null,
    string? OwnerDisplayName = null,
    DateTime? ArchivedAt = null,
    string? Kind = null,
    int DelegateCount = 0)
{
    /// <summary>True when the agent has been archived (a list never returns one; a read by id does).</summary>
    public bool IsArchived => ArchivedAt is not null;
}

/// <summary>One agent version with all of its content and pinned tool versions.</summary>
/// <remarks>RowVersion is the publish concurrency token (16 hex characters): the ETag of the version.
/// A publish must send the value the reviewer saw; any later save of the draft changes it.
/// IsArchived is true when the owning agent has been archived; a run refuses to start from an archived agent.
/// MaxToolCallsPerResponse and MaxToolCallsPerNode are the version's tool-call caps (amended 2026-11-12); on a Published version they are
/// the publish-time snapshot and never change. InputSchemaJson and OutputSchemaJson (ADR 0002) are the optional contract schemas as opaque JSON text,
/// null for a schema-less agent; on a Published version they are frozen by a SQL trigger. ToolResultWindow (build-agent-execution-performance) is the optional
/// per-version count of newest tool results kept in full (null = tenant default); frozen on a Published version like the caps.
/// Capabilities (build-capabilities-17a) are the declared "may use Browser on this connection" rows; the store always fills the list (empty when none), a null only comes from code that builds the record by hand.
/// Rows are frozen by a SQL trigger once the version is Published. Kind (build-agents-as-tools, migration 0086) is the version's kind from ref.AgentKinds, frozen once Published; DelegateVersionIds are the
/// published agent versions this version may call (agents.AgentVersionDelegates), frozen with the version like tool pins; the store always fills the list (empty when none).</remarks>
public sealed record AgentVersionDefinition(
    Guid AgentVersionId,
    Guid AgentId,
    Guid? ProjectId,
    string AgentName,
    int VersionNumber,
    DefinitionStatus Status,
    string SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    Guid AuthoredBy,
    Guid? PublishedBy,
    DateTime CreatedAt,
    DateTime? PublishedAt,
    IReadOnlyList<Guid> ToolVersionIds,
    string RowVersion,
    bool IsArchived = false,
    int MaxToolCallsPerResponse = AgentToolCallLimits.DefaultPerResponse,
    int MaxToolCallsPerNode = AgentToolCallLimits.DefaultPerNode,
    string? InputSchemaJson = null,
    string? OutputSchemaJson = null,
    int? ToolResultWindow = null,
    IReadOnlyList<CapabilityDeclaration>? Capabilities = null,
    string Kind = Delegation.AgentKinds.Reasoning,
    IReadOnlyList<Guid>? DelegateVersionIds = null);

/// <summary>Tool-call caps: how many calls one model response may make, and how many one agent.invoke node may make in total.</summary>
/// <param name="MaxToolCallsPerResponse">Per model response, 1 to 64.</param>
/// <param name="MaxToolCallsPerNode">Per node execution, 1 to 1000, never below the per-response cap.</param>
public sealed record AgentToolCallLimits(int MaxToolCallsPerResponse, int MaxToolCallsPerNode)
{
    /// <summary>Built-in fallback for the per-response cap when no configuration overrides it (the old fixed value).</summary>
    public const int DefaultPerResponse = 8;

    /// <summary>Built-in fallback for the per-node cap when no configuration overrides it (the old fixed value).</summary>
    public const int DefaultPerNode = 32;

    /// <summary>The largest per-response cap any version or tenant maximum may hold (matches the database CHECK).</summary>
    public const int AbsolutePerResponse = 64;

    /// <summary>The largest per-node cap any version or tenant maximum may hold (matches the database CHECK).</summary>
    public const int AbsolutePerNode = 1000;

    /// <summary>Platform default for how many of the newest tool results an agent run keeps in full (used when neither the version nor the tenant sets one).</summary>
    public const int DefaultToolResultWindow = 3;

    /// <summary>The largest tool-result window any version or tenant may set (matches the database CHECK); 0 turns windowing off.</summary>
    public const int AbsoluteToolResultWindow = 50;

    /// <summary>The smaller of each cap in two sets; the result keeps per-response not above per-node when both inputs do.</summary>
    /// <param name="other">The set to take the minimum with.</param>
    /// <returns>The element-wise minimum.</returns>
    public AgentToolCallLimits MinWith(AgentToolCallLimits other) => new(
        Math.Min(MaxToolCallsPerResponse, other.MaxToolCallsPerResponse),
        Math.Min(MaxToolCallsPerNode, other.MaxToolCallsPerNode));
}

/// <summary>A tenant's tool-call maximum as the admin screen and the Runner see it (spec section 21, amended 2026-11-12).</summary>
/// <param name="MaxToolCallsPerResponse">The tenant maximum per response: no version may exceed it, and a run is held to it.</param>
/// <param name="MaxToolCallsPerNode">The tenant maximum per node.</param>
/// <param name="IsPlatformDefault">True when the tenant has not set a maximum, so the platform defaults apply.</param>
/// <param name="PlatformDefaultMaxToolCallsPerResponse">The configured platform default per response.</param>
/// <param name="PlatformDefaultMaxToolCallsPerNode">The configured platform default per node.</param>
/// <param name="UpdatedAt">When the tenant last changed it (UTC), or null when never.</param>
/// <param name="UpdatedByUserId">Who last changed it, or null.</param>
/// <param name="ToolResultWindow">The tenant default tool-result window (0 to 50), or null for the platform default of 3.</param>
/// <param name="MaxDelegationDepth">How many levels of called agents a run may go below the workflow step's agent (1 to the hard maximum 3; 3 when the tenant never set it). Build-agents-as-tools.</param>
public sealed record AgentToolCallSettings(
    int MaxToolCallsPerResponse,
    int MaxToolCallsPerNode,
    bool IsPlatformDefault,
    int PlatformDefaultMaxToolCallsPerResponse,
    int PlatformDefaultMaxToolCallsPerNode,
    DateTime? UpdatedAt,
    Guid? UpdatedByUserId,
    int? ToolResultWindow = null,
    int MaxDelegationDepth = AgentPlatform.AgentCatalog.Domain.Rules.DelegationLimits.DefaultMaxDepth)
{
    /// <summary>The two maximums as a caps pair.</summary>
    /// <returns>The tenant maximum.</returns>
    public AgentToolCallLimits ToLimits() => new(MaxToolCallsPerResponse, MaxToolCallsPerNode);
}

/// <summary>A tenant's stored tool-call maximum row, as the store reads it.</summary>
/// <param name="Limits">The two maximums.</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
/// <param name="UpdatedByUserId">Who changed it, or null.</param>
/// <param name="ToolResultWindow">The tenant default tool-result window, or null for the platform default.</param>
/// <param name="MaxDelegationDepth">The stored delegation depth limit (1 to 3; the column default is 3).</param>
public sealed record TenantAgentSettingsRow(
    AgentToolCallLimits Limits, DateTime UpdatedAt, Guid? UpdatedByUserId, int? ToolResultWindow = null,
    int MaxDelegationDepth = AgentPlatform.AgentCatalog.Domain.Rules.DelegationLimits.DefaultMaxDepth);

/// <summary>One agent with every version. An addition beyond section 21.</summary>
/// <param name="Agent">The agent summary.</param>
/// <param name="Versions">Every version.</param>
/// <param name="IntendedTools">The tools a template use intended for this agent (agents.AgentTemplateTools), with each tool's latest status; empty for an agent not made from a template. Server-computed, tenant-scoped.</param>
public sealed record AgentDetail(AgentSummary Agent, IReadOnlyList<AgentVersionDefinition> Versions, IReadOnlyList<IntendedTool>? IntendedTools = null)
{
    /// <summary>The intended tools, never null (empty when none).</summary>
    public IReadOnlyList<IntendedTool> IntendedTools { get; init; } = IntendedTools ?? Array.Empty<IntendedTool>();
}

/// <summary>A tool a template use intended for an agent, with where it stands now.</summary>
/// <param name="ToolId">The tool.</param>
/// <param name="Name">The tool's name.</param>
/// <param name="LatestStatus">Status of the tool's newest version (Draft or Published), or null when it has no version.</param>
/// <param name="LatestPublishedVersionId">The newest Published version, or null when none is published yet.</param>
public sealed record IntendedTool(Guid ToolId, string Name, string? LatestStatus, Guid? LatestPublishedVersionId);

/// <summary>Creates a tool.</summary>
/// <param name="ProjectId">The project the tool belongs to, or null for tenant-wide.</param>
/// <param name="Name">The name the model sees: letters, digits, underscore and hyphen, 1 to 64 characters.</param>
/// <param name="Description">What the tool does, 1 to 1000 characters; the model reads it.</param>
public sealed record CreateToolRequest(Guid? ProjectId, string Name, string Description);

/// <summary>The editable content of a tool version. It holds no secret, only a credential pointer.</summary>
/// <param name="ConnectorType">Must exist in the connector registry.</param>
/// <param name="OperationConfigJson">Connector-specific operation settings (a JSON object); secret-looking keys are refused.</param>
/// <param name="InputSchemaJson">JSON Schema (an object) of the arguments the model supplies.</param>
/// <param name="SideEffect">ReadOnly or Write.</param>
/// <param name="CredentialTargetType">The kind of credential target, or null with a null scope.</param>
/// <param name="CredentialScopeName">The credential scope name, or null with a null target type.</param>
/// <param name="ConnectorOperationKey">The connector operation this tool performs (connectors.ConnectorOperations), or null for the
/// connector's default operation ("request" for HttpApi). A key the connector does not have is a validation error; a Planned
/// operation is refused with OPERATION_NOT_AVAILABLE.</param>
public sealed record ToolDraft(
    string ConnectorType,
    string OperationConfigJson,
    string InputSchemaJson,
    ToolSideEffect SideEffect,
    string? CredentialTargetType,
    string? CredentialScopeName,
    string? ConnectorOperationKey = null,
    DefinitionPin? Pin = null);

/// <summary>The pin of a definition-backed tool (build-connector-framework, D5): the definition version, the connection and the operation of that
/// version. When set, the store forces ConnectorType HttpApi, operation key definition, side effect ReadOnly and an empty operation config, copies the
/// connection's active revision's credential pair and derives the input schema (C24, C25, C30).</summary>
/// <param name="DefinitionVersionId">A Published definition version of the caller's tenant.</param>
/// <param name="ConnectionId">A connection of the caller's tenant whose definition is the version's definition.</param>
/// <param name="OperationKey">An operation key of that version's manifest.</param>
/// <param name="MaxRecordsPerCall">An optional tool-level record cap, 1 to 1,000 (never above the connection's).</param>
/// <param name="FixedParametersJson">Tool-fixed parameter values as a JSON object (S5 / C30), or null. Names must be declared by the operation, values obey the parameter rules,
/// and the model never sees or sets them: they are removed from the derived input schema and merged by the request builder. Frozen at publish.</param>
public sealed record DefinitionPin(Guid DefinitionVersionId, Guid ConnectionId, string OperationKey, int? MaxRecordsPerCall, string? FixedParametersJson = null);

/// <summary>A non-blocking finding of an agent publish (S4 / C45): the publish went through, and the reviewer should know.</summary>
/// <param name="Code">A stable code, for example READ_AND_WRITE_TOOLS_COMBINED.</param>
/// <param name="Message">A sentence safe to show to a user.</param>
public sealed record PublishWarning(string Code, string Message);

/// <summary>The outcome of an agent publish: always published when it returns; Warnings may be empty.</summary>
/// <param name="Warnings">The non-blocking warnings (S4: a definition-backed tool pinned together with a Write tool).</param>
public sealed record AgentPublishResult(IReadOnlyList<PublishWarning> Warnings);

/// <summary>One tool in a list.</summary>
public sealed record ToolSummary(
    Guid ToolId,
    Guid? ProjectId,
    string Name,
    string Description,
    DateTime CreatedAt,
    int? LatestVersionNumber,
    Guid? DraftVersionId,
    Guid? LatestPublishedVersionId,
    int? LatestPublishedVersionNumber,
    string? ProjectName = null,
    DateTime? ArchivedAt = null)
{
    /// <summary>True when the tool has been archived. Only a caller holding tools.archive can list archived tools; a read by id returns them to anyone with agents.view.</summary>
    public bool IsArchived => ArchivedAt is not null;
}

/// <summary>One tool version with all of its content.</summary>
/// <remarks>ToolName and ToolDescription are what the model sees. For a Published version they are the values
/// captured at publish and never change; for a Draft they are the tool's current values. RowVersion is the
/// publish concurrency token, as for agent versions. IsArchived is true when the owning tool has been archived (amended 2026-11-12):
/// an archived tool cannot be added to an agent draft, published into an agent version, promoted, or run.
/// ConnectorOperationKey (migration 0044) is the stored operation key, null meaning the connector's default. OperationStatus is the
/// catalog status ("Available" or "Planned") of the EFFECTIVE operation, resolved by the store on every read; it is null when the
/// effective operation has no catalog row (a non-HttpApi connector with no key). A Planned operation is refused everywhere it could run.</remarks>
public sealed record ToolVersionDefinition(
    Guid ToolVersionId,
    Guid ToolId,
    Guid? ProjectId,
    string ToolName,
    string ToolDescription,
    int VersionNumber,
    DefinitionStatus Status,
    string ConnectorType,
    string OperationConfigJson,
    string InputSchemaJson,
    ToolSideEffect SideEffect,
    string? CredentialTargetType,
    string? CredentialScopeName,
    Guid AuthoredBy,
    Guid? PublishedBy,
    DateTime CreatedAt,
    DateTime? PublishedAt,
    string RowVersion,
    bool IsArchived = false,
    string? ConnectorOperationKey = null,
    string? OperationStatus = null,
    bool ConnectorHasAvailableOperation = false,
    Guid? ConnectorDefinitionVersionId = null,
    Guid? ConnectionId = null,
    string? DefinitionOperationKey = null,
    int? MaxRecordsPerCall = null,
    string? DefinitionRefusalCode = null,
    string? FixedParametersJson = null,
    bool OperationIsInternal = false)
{
    /// <summary>True when any of the three definition pin columns is set: this tool runs a connector definition, never the legacy request path (C25).</summary>
    public bool IsDefinitionBacked => ConnectorDefinitionVersionId is not null || ConnectionId is not null || DefinitionOperationKey is not null;

    /// <summary>
    /// Set only by the store's publish, under the publish lock (build-destination-simplification deliverable 4): the refusal code of the browser tool's fixed Credential asset
    /// (SECURE_TEXT_ASSET_NOT_FOUND or SECURE_TEXT_SCOPE_MISMATCH), or null when the asset is usable or the version types no secure text. Never read from a request.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SecureTextAssetRefusalCode { get; init; }

    /// <summary>The pin as a draft pin (for re-validation at publish), or null for a legacy tool.</summary>
    public DefinitionPin? Pin => ConnectorDefinitionVersionId is { } v && ConnectionId is { } c && DefinitionOperationKey is { } k ? new DefinitionPin(v, c, k, MaxRecordsPerCall, FixedParametersJson) : null;

    /// <summary>The operation key this version effectively uses: the stored key, else the connector's default ("request" for HttpApi), else null.</summary>
    public string? EffectiveOperationKey => Domain.Rules.ConnectorOperationRule.EffectiveOperationKey(ConnectorType, ConnectorOperationKey);

    /// <summary>
    /// The code to refuse this version with because its connector or operation is not Available (CONNECTOR_NOT_AVAILABLE when the
    /// connector has no Available operation, else OPERATION_NOT_AVAILABLE for a Planned operation), or null when neither applies.
    /// ConnectorHasAvailableOperation is resolved by the store with OperationStatus (false when unresolved: the rule fails closed).
    /// </summary>
    public string? AvailabilityRefusalCode =>
        Domain.Rules.ConnectorOperationRule.RefusalCode(OperationStatus, ConnectorHasAvailableOperation, OperationIsInternal && !IsDefinitionBacked);

    /// <summary>A sentence explaining the availability refusal, safe to show to a user; empty when there is none.</summary>
    public string AvailabilityRefusalMessage => AvailabilityRefusalCode switch
    {
        Domain.Rules.ConnectorOperationRule.ConnectorNotAvailableCode =>
            $"Connector '{ConnectorType}' has no available operation: no runtime has registered it on this platform, so its tools cannot be used yet.",
        Domain.Rules.ConnectorOperationRule.NotAvailableCode =>
            OperationIsInternal && !IsDefinitionBacked
                ? $"The operation '{EffectiveOperationKey}' of connector '{ConnectorType}' is an internal engine entry and cannot be chosen directly."
                : $"The operation '{EffectiveOperationKey}' of connector '{ConnectorType}' is planned and has no runtime yet.",
        _ => string.Empty
    };
}

/// <summary>One tool with every version. An addition beyond section 21.</summary>
public sealed record ToolDetail(ToolSummary Tool, IReadOnlyList<ToolVersionDefinition> Versions);

/// <summary>One workflow version that pins an agent version in an agent.invoke node (the "where used" answer for an agent).</summary>
/// <param name="WorkflowId">The workflow definition.</param>
/// <param name="WorkflowName">The workflow's name.</param>
/// <param name="ProjectId">The workflow's project, or null when it has none.</param>
/// <param name="WorkflowVersionId">The workflow version that holds the pin.</param>
/// <param name="WorkflowVersionNumber">That version's number.</param>
/// <param name="WorkflowVersionStatus">That version's status text (Draft, Approved and so on).</param>
/// <param name="AgentVersionId">The pinned agent version.</param>
public sealed record WorkflowPinUsage(
    Guid WorkflowId,
    string WorkflowName,
    Guid? ProjectId,
    Guid WorkflowVersionId,
    int WorkflowVersionNumber,
    string WorkflowVersionStatus,
    Guid AgentVersionId);

/// <summary>The answer of an agent "where used" read: the confirmed, visible pins and whether the list was cut short.</summary>
/// <param name="Workflows">The confirmed pins in workflows the caller may see, at most the reader's result cap.</param>
/// <param name="Truncated">True when more pins may exist than were returned (the result cap or the scan bound was reached), so an
/// empty or short list must not be read as "unused".</param>
public sealed record WorkflowPinUsageResult(IReadOnlyList<WorkflowPinUsage> Workflows, bool Truncated);

/// <summary>One agent version that pins a version of a tool (the "where used" answer for a tool).</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="AgentName">The agent's name.</param>
/// <param name="AgentProjectId">The agent's project, or null for tenant-wide.</param>
/// <param name="AgentVersionId">The agent version that pins the tool.</param>
/// <param name="AgentVersionNumber">That version's number.</param>
/// <param name="AgentVersionStatus">Draft or Published.</param>
/// <param name="ToolVersionId">The pinned tool version.</param>
/// <param name="ToolVersionNumber">The pinned tool version's number.</param>
public sealed record AgentToolPinUsage(
    Guid AgentId,
    string AgentName,
    Guid? AgentProjectId,
    Guid AgentVersionId,
    int AgentVersionNumber,
    string AgentVersionStatus,
    Guid ToolVersionId,
    int ToolVersionNumber);
