// File: ResolvedAgentPin.cs
// What the Agent Catalog says about one agent version a graph pins with an agent.invoke node,
// resolved by the Registry's Infrastructure for the same tenant that owns the workflow. The promotion
// gate (PromotionGraphValidator) and the credential-scope derivation (CredentialScopeDeriver) both read
// this shape, so the panel's read and the enforced promote path judge the same facts.

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>One tool version pinned by an agent version, with the facts promotion needs about it.</summary>
/// <param name="ToolVersionId">The pinned tool version.</param>
/// <param name="ToolName">The name the model sees (captured at publish), or the tool version id text when not yet published.</param>
/// <param name="IsPublished">Whether the tool version is Published.</param>
/// <param name="CredentialTargetType">The credential target type the tool asks for, or null when it needs no credential.</param>
/// <param name="CredentialScopeName">The credential scope name the tool asks for, or null when it needs no credential.</param>
/// <param name="IsArchived">Whether the owning tool has been archived (amended 2026-11-12); promotion refuses an agent version that pins one.</param>
/// <param name="IsOperationPlanned">Whether the tool version's effective connector operation is Planned in the operations catalog (it has no runtime); promotion refuses it with OPERATION_NOT_AVAILABLE.</param>
/// <param name="OperationKey">The effective connector operation key, for the message; null when unknown.</param>
/// <param name="OperationRefusalCode">OPERATION_NOT_AVAILABLE or CONNECTOR_NOT_AVAILABLE when the operations catalog says the tool's operation or connector cannot run; null otherwise. When null and <paramref name="IsOperationPlanned"/> is true the code is OPERATION_NOT_AVAILABLE.</param>
/// <param name="DefinitionRefusalCode">For a definition-backed tool: DEFINITION_VERSION_NOT_PUBLISHED, CONNECTION_ARCHIVED, CONNECTION_NOT_ACTIVE or CONNECTION_CHANGED; null when usable.</param>
/// <param name="ProjectId">The project the tool belongs to, or null for a tenant-level tool (build-run-tool-step: a tool.run node may pin a project tool only in a workflow of that project).</param>
/// <param name="ToolId">The tool the version belongs to (build-run-tool-step: cross-checked against the node's ToolId).</param>
/// <param name="HasRuntime">Whether ConnectorOperationRule.HasRuntime holds for the tool's connector and effective operation (exact, ordinal): the Runner refuses a tool without one with OPERATION_NOT_AVAILABLE.</param>
public sealed record ResolvedToolPin(
    Guid ToolVersionId,
    string ToolName,
    bool IsPublished,
    string? CredentialTargetType,
    string? CredentialScopeName,
    bool IsArchived = false,
    bool IsOperationPlanned = false,
    string? OperationKey = null,
    string? OperationRefusalCode = null,
    string? DefinitionRefusalCode = null,
    Guid? ProjectId = null,
    Guid? ToolId = null,
    bool HasRuntime = true);

/// <summary>What the operations catalog says about the connector operation one toolkit.http node names (build-connector-operations-catalog).</summary>
/// <param name="NodeId">The graph node.</param>
/// <param name="ConnectorType">The node's connector type (default HttpApi).</param>
/// <param name="EffectiveOperationKey">The operation the node effectively uses (HttpApi with no key means request); null when the connector has no default and none was named.</param>
/// <param name="RefusalCode">CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE when the node cannot run; null when it can.</param>
/// <param name="IsHttpApiRequest">Whether the node is the HttpApi request operation, the only one that requires a Url.</param>
public sealed record ToolkitNodeAvailability(
    string NodeId,
    string ConnectorType,
    string? EffectiveOperationKey,
    string? RefusalCode,
    bool IsHttpApiRequest);

/// <summary>One pinned agent version, as resolved for a single tenant. A missing or other-tenant version is simply absent from the resolution.</summary>
/// <param name="AgentVersionId">The pinned agent version.</param>
/// <param name="AgentId">The agent that version belongs to.</param>
/// <param name="IsPublished">Whether the version is Published (a Draft is refused).</param>
/// <param name="IsArchived">Whether the owning agent has been archived.</param>
/// <param name="Tools">The tool versions the agent version pins that resolved for this tenant.</param>
/// <param name="PinnedToolCount">How many tool versions the agent version pins in all, or null when unknown. When it exceeds <paramref name="Tools"/>'s count, a pinned tool version did not resolve (missing or another tenant's).</param>
/// <param name="InputSchemaJson">The pinned version's input JSON Schema as opaque JSON text, or null for a schema-less agent (ADR 0002).</param>
/// <param name="OutputSchemaJson">The pinned version's output JSON Schema (the envelope's result) as opaque JSON text, or null for a schema-less agent (ADR 0002).</param>
/// <param name="DelegateVersionIds">The agent versions this version pins as delegates (agents as tools), or null when none or unknown. Used to follow the pinned graph for credential scopes.</param>
/// <param name="CapabilityConnectionIds">The connection ids of this version's declared capabilities (a capability with no connection, such as calculate, adds none), or null when none. Their Active credential pairs are declared with the workflow version.</param>
public sealed record ResolvedAgentPin(
    Guid AgentVersionId,
    Guid AgentId,
    bool IsPublished,
    bool IsArchived,
    IReadOnlyList<ResolvedToolPin> Tools,
    int? PinnedToolCount = null,
    string? InputSchemaJson = null,
    string? OutputSchemaJson = null,
    IReadOnlyList<Guid>? DelegateVersionIds = null,
    IReadOnlyList<Guid>? CapabilityConnectionIds = null);
