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
public sealed record AgentDraft(
    string SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    IReadOnlyList<Guid> ToolVersionIds);

/// <summary>One agent in a list.</summary>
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
    int? LatestPublishedVersionNumber);

/// <summary>One agent version with all of its content and pinned tool versions.</summary>
/// <remarks>RowVersion is the publish concurrency token (16 hex characters): the ETag of the version.
/// A publish must send the value the reviewer saw; any later save of the draft changes it.
/// IsArchived is true when the owning agent has been archived; a run refuses to start from an archived agent.</remarks>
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
    bool IsArchived = false);

/// <summary>One agent with every version. An addition beyond section 21.</summary>
public sealed record AgentDetail(AgentSummary Agent, IReadOnlyList<AgentVersionDefinition> Versions);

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
public sealed record ToolDraft(
    string ConnectorType,
    string OperationConfigJson,
    string InputSchemaJson,
    ToolSideEffect SideEffect,
    string? CredentialTargetType,
    string? CredentialScopeName);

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
    int? LatestPublishedVersionNumber);

/// <summary>One tool version with all of its content.</summary>
/// <remarks>ToolName and ToolDescription are what the model sees. For a Published version they are the values
/// captured at publish and never change; for a Draft they are the tool's current values. RowVersion is the
/// publish concurrency token, as for agent versions.</remarks>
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
    string RowVersion);

/// <summary>One tool with every version. An addition beyond section 21.</summary>
public sealed record ToolDetail(ToolSummary Tool, IReadOnlyList<ToolVersionDefinition> Versions);
