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
public sealed record AgentDraft(
    string SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    IReadOnlyList<Guid> ToolVersionIds,
    int? MaxToolCallsPerResponse = null,
    int? MaxToolCallsPerNode = null);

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
/// IsArchived is true when the owning agent has been archived; a run refuses to start from an archived agent.
/// MaxToolCallsPerResponse and MaxToolCallsPerNode are the version's tool-call caps (amended 2026-11-12); on a Published version they are
/// the publish-time snapshot and never change.</remarks>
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
    int MaxToolCallsPerNode = AgentToolCallLimits.DefaultPerNode);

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
public sealed record AgentToolCallSettings(
    int MaxToolCallsPerResponse,
    int MaxToolCallsPerNode,
    bool IsPlatformDefault,
    int PlatformDefaultMaxToolCallsPerResponse,
    int PlatformDefaultMaxToolCallsPerNode,
    DateTime? UpdatedAt,
    Guid? UpdatedByUserId)
{
    /// <summary>The two maximums as a caps pair.</summary>
    /// <returns>The tenant maximum.</returns>
    public AgentToolCallLimits ToLimits() => new(MaxToolCallsPerResponse, MaxToolCallsPerNode);
}

/// <summary>A tenant's stored tool-call maximum row, as the store reads it.</summary>
/// <param name="Limits">The two maximums.</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
/// <param name="UpdatedByUserId">Who changed it, or null.</param>
public sealed record TenantAgentSettingsRow(AgentToolCallLimits Limits, DateTime UpdatedAt, Guid? UpdatedByUserId);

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
/// publish concurrency token, as for agent versions. IsArchived is true when the owning tool has been archived (amended 2026-11-12):
/// an archived tool cannot be added to an agent draft, published into an agent version, promoted, or run.</remarks>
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
    bool IsArchived = false);

/// <summary>One tool with every version. An addition beyond section 21.</summary>
public sealed record ToolDetail(ToolSummary Tool, IReadOnlyList<ToolVersionDefinition> Versions);
