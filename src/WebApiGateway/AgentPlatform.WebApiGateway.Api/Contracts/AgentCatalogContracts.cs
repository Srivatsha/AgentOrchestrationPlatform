// File: AgentCatalogContracts.cs
// HTTP request bodies for the Agent Catalog routes (spec section 21). They carry content only: no
// tenant id, no user id, no owner, no author. Those come from the validated caller. The response
// bodies are the Application models themselves (AgentSummary, AgentDetail, ToolDetail and so on),
// none of which can hold a credential value.

using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Body of POST /api/v1/agents.</summary>
/// <param name="ProjectId">Project the agent belongs to, or null for tenant-wide.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Optional description.</param>
public sealed record CreateAgentHttpRequest(Guid? ProjectId, string? Name, string? Description);

/// <summary>Body of PATCH /api/v1/agents/{agentId}.</summary>
/// <param name="Name">The new display name; null keeps the current one.</param>
/// <param name="Description">The new description; null keeps the current one, empty clears it.</param>
public sealed record UpdateAgentHttpRequest(string? Name, string? Description);

/// <summary>Body of PUT /api/v1/agents/{agentId}/draft.</summary>
/// <param name="SystemInstructions">System prompt.</param>
/// <param name="ModelAlias">A configured logical alias, or null for the default route.</param>
/// <param name="MaxIterations">Reasoning-loop iteration bound.</param>
/// <param name="MaxContextTokens">Context size bound.</param>
/// <param name="ToolVersionIds">Pinned tool versions (the allow-list); null means none.</param>
/// <param name="MaxToolCallsPerResponse">Most tool calls the model may make in one response (1 to 64, at most the tenant maximum); null means the platform default (lowered to the tenant maximum).</param>
/// <param name="MaxToolCallsPerNode">Most tool calls one agent.invoke node may make in total (1 to 1000, at least the per-response cap, at most the tenant maximum); null means the platform default (lowered to the tenant maximum).</param>
/// <param name="InputSchemaJson">Optional JSON Schema of the agent's input, as JSON text; null means a schema-less agent ({ text }). Passed through opaquely (ADR 0002).</param>
/// <param name="OutputSchemaJson">Optional JSON Schema of the output envelope's result, as JSON text; null means a schema-less agent ({ text }). Passed through opaquely (ADR 0002).</param>
/// <param name="ToolResultWindow">Optional: how many of the newest tool results a run keeps in full (0 to 50; 0 keeps all); null means the tenant default, then the platform default of 3.</param>
/// <param name="Capabilities">Optional capabilities this version may use (build-capabilities-17a); replaces the draft's declarations; null or empty means none.</param>
/// <param name="Kind">Optional kind from ref.AgentKinds (build-agents-as-tools; only an available kind, today Reasoning); null keeps the draft's kind.</param>
/// <param name="DelegateVersionIds">Optional published agent versions this version may call (build-agents-as-tools); null KEEPS the draft's pins, a list (even empty) replaces them.</param>
public sealed record SaveAgentDraftHttpRequest(
    string? SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    IReadOnlyList<Guid>? ToolVersionIds,
    int? MaxToolCallsPerResponse = null,
    int? MaxToolCallsPerNode = null,
    string? InputSchemaJson = null,
    string? OutputSchemaJson = null,
    int? ToolResultWindow = null,
    IReadOnlyList<CapabilityDeclarationHttpDto>? Capabilities = null,
    string? Kind = null,
    IReadOnlyList<Guid>? DelegateVersionIds = null);

/// <summary>One declared capability in a draft save (build-capabilities-17a): names and ids only, never a value.</summary>
/// <param name="CapabilityKey">A key from GET /api/v1/capability-types (browser, sql, calculate).</param>
/// <param name="ConnectionId">The one fixed connection; omit (null) for a capability that uses none (calculate).</param>
/// <param name="AllowedOperations">The connector operation keys the version may use (at least one).</param>
/// <param name="SecureTextAssetName">Optional NAME of a Credential asset the builder fixes for typing a login (browser only; never a value).</param>
public sealed record CapabilityDeclarationHttpDto(
    string? CapabilityKey,
    Guid? ConnectionId,
    IReadOnlyList<string>? AllowedOperations,
    string? SecureTextAssetName = null);

/// <summary>Body of PUT /api/v1/agents/settings: the tenant-wide maximum for agent tool calls.</summary>
/// <param name="MaxToolCallsPerResponse">The most tool calls any agent version may allow per model response (1 to 64).</param>
/// <param name="MaxToolCallsPerNode">The most tool calls any agent version may allow per node (1 to 1000, at least the per-response value).</param>
/// <param name="ToolResultWindow">Optional tenant default for how many of the newest tool results a run keeps in full (0 to 50; 0 keeps all); null stores the platform default of 3.</param>
public sealed record AgentSettingsHttpBody(int MaxToolCallsPerResponse, int MaxToolCallsPerNode, int? ToolResultWindow = null);

/// <summary>Body of PUT /api/v1/agents/settings/delegation: the tenant's delegation depth limit (build-agents-as-tools).</summary>
/// <param name="MaxDelegationDepth">How many levels of called agents may sit below the workflow step's agent: 1 to 3. 0 and 4 or more are refused with code DELEGATION_DEPTH_SETTING_INVALID.</param>
public sealed record AgentDelegationSettingsHttpBody(int MaxDelegationDepth);

/// <summary>One agent kind (a row of ref.AgentKinds) in GET /api/v1/agents/kinds.</summary>
/// <param name="Code">The stable kind code (Reasoning, Deterministic, External); matches the "kind" field of versions, delegates and the callable list.</param>
/// <param name="ShortLabel">The chip label (AI, Deterministic, External).</param>
/// <param name="Label">The full name shown to people.</param>
/// <param name="Description">What the kind is.</param>
/// <param name="IsAvailable">True when agents of this kind may be built now.</param>
/// <param name="SortOrder">Display order.</param>
public sealed record AgentKindHttpItem(string Code, string ShortLabel, string Label, string Description, bool IsAvailable, int SortOrder);

/// <summary>Response of GET /api/v1/agents/kinds: the kinds in display order (reference data, no tenant data).</summary>
/// <param name="Kinds">The kinds.</param>
public sealed record AgentKindsHttpResponse(IReadOnlyList<AgentKindHttpItem> Kinds);

/// <summary>Response of GET /api/v1/agents/versions/{id}/delegates and the delegate pin routes (build-agents-as-tools): the pinned callees with their contract fields.</summary>
/// <param name="AgentVersionId">The caller's version.</param>
/// <param name="Delegates">One entry per pin: name, version, kind, description, input and output schemas, callable flag and the refusal when not callable.</param>
public sealed record AgentDelegatesHttpResponse(Guid AgentVersionId, IReadOnlyList<AgentPlatform.AgentCatalog.Application.Delegation.AgentDelegateInfo> Delegates);

/// <summary>Response of GET /api/v1/agents/callable (build-agents-as-tools): the picker.</summary>
/// <param name="Agents">Published, schema-complete versions the agent may reach, callable ones first; a refused one carries its code and reason so the Console can grey it.</param>
public sealed record CallableAgentsHttpResponse(IReadOnlyList<AgentPlatform.AgentCatalog.Application.Delegation.AgentDelegateInfo> Agents);

/// <summary>Body of POST /api/v1/tools.</summary>
/// <param name="ProjectId">Project the tool belongs to, or null for tenant-wide.</param>
/// <param name="Name">The name the model sees.</param>
/// <param name="Description">What the tool does.</param>
public sealed record CreateToolHttpRequest(Guid? ProjectId, string? Name, string? Description);

/// <summary>Body of PUT /api/v1/tools/{toolId}/draft. Holds no secret, only a credential pointer.</summary>
/// <param name="ConnectorType">A connector type from the connector registry.</param>
/// <param name="OperationConfigJson">Connector-specific operation settings, a JSON object.</param>
/// <param name="InputSchemaJson">JSON Schema of the model-supplied arguments, a JSON object.</param>
/// <param name="SideEffect">"ReadOnly" or "Write".</param>
/// <param name="CredentialTargetType">Credential target type, or null with a null scope.</param>
/// <param name="CredentialScopeName">Credential scope name, or null with a null target type.</param>
/// <param name="ConnectorOperationKey">The connector operation the tool performs, or null for the connector's default ("request" for HttpApi). A Planned operation is refused with code OPERATION_NOT_AVAILABLE.</param>
/// <param name="ConnectorDefinitionVersionId">Definition-backed tool: the Published connector definition version to pin (the three pin ids are given together, or none).</param>
/// <param name="ConnectionId">Definition-backed tool: the tenant connection (with an Active revision) to run against.</param>
/// <param name="DefinitionOperationKey">Definition-backed tool: the operation key within the pinned definition version.</param>
/// <param name="MaxRecordsPerCall">Definition-backed tool: optional tool-level record cap, 1 to 1,000; never above the connection's cap.</param>
/// <param name="FixedParameters">Definition-backed tool: optional JSON object of parameter values the tool fixes (S5). Names must be declared by the operation, values obey the parameter rules, no secret-like values; the fixed names leave the model's input schema. Errors: 400 with code FIXED_PARAMETERS_INVALID.</param>
public sealed record SaveToolDraftHttpRequest(
    string? ConnectorType,
    string? OperationConfigJson,
    string? InputSchemaJson,
    string? SideEffect,
    string? CredentialTargetType,
    string? CredentialScopeName,
    string? ConnectorOperationKey = null,
    Guid? ConnectorDefinitionVersionId = null,
    Guid? ConnectionId = null,
    string? DefinitionOperationKey = null,
    int? MaxRecordsPerCall = null,
    System.Text.Json.JsonElement? FixedParameters = null);

/// <summary>Response of GET /api/v1/agents/{agentId}/usage: the workflow versions that pin any version of the agent.</summary>
/// <param name="AgentId">The agent.</param>
/// <param name="Workflows">One entry per (workflow version, pinned agent version) the caller may see; workflows in projects the caller cannot reach are omitted, not flagged.</param>
/// <param name="Truncated">True when the server stopped at its result cap or scan bound, so more pins may exist: a short or empty list must not be read as "unused".</param>
public sealed record AgentUsageHttpResponse(Guid AgentId, IReadOnlyList<AgentWorkflowUsageHttpDto> Workflows, bool Truncated = false);

/// <summary>One workflow version that pins an agent version.</summary>
/// <param name="WorkflowId">The workflow.</param>
/// <param name="WorkflowName">The workflow's name.</param>
/// <param name="ProjectId">The workflow's project, or null when it has none.</param>
/// <param name="WorkflowVersionId">The workflow version holding the pin.</param>
/// <param name="WorkflowVersionNumber">That version's number.</param>
/// <param name="WorkflowVersionStatus">That version's status.</param>
/// <param name="AgentVersionId">The pinned agent version.</param>
/// <param name="AgentVersionNumber">The pinned agent version's number.</param>
/// <param name="ProjectName">The workflow's project name (added by build-workflow-names-per-project), released only for a project the caller may reach; null when the workflow has no project.</param>
public sealed record AgentWorkflowUsageHttpDto(
    Guid WorkflowId,
    string WorkflowName,
    Guid? ProjectId,
    Guid WorkflowVersionId,
    int WorkflowVersionNumber,
    string WorkflowVersionStatus,
    Guid AgentVersionId,
    int AgentVersionNumber,
    string? ProjectName = null);

/// <summary>Response of GET /api/v1/tools/{toolId}/usage: the agent versions that pin any version of the tool.</summary>
/// <param name="ToolId">The tool.</param>
/// <param name="Agents">One entry per (agent version, pinned tool version) in the caller's tenant.</param>
public sealed record ToolUsageHttpResponse(Guid ToolId, IReadOnlyList<AgentToolPinUsage> Agents);
