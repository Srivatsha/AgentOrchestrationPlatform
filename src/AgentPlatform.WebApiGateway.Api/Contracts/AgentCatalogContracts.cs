// File: AgentCatalogContracts.cs
// HTTP request bodies for the Agent Catalog routes (spec section 21). They carry content only: no
// tenant id, no user id, no owner, no author. Those come from the validated caller. The response
// bodies are the Application models themselves (AgentSummary, AgentDetail, ToolDetail and so on),
// none of which can hold a credential value.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Body of POST /api/v1/agents.</summary>
/// <param name="ProjectId">Project the agent belongs to, or null for tenant-wide.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Optional description.</param>
public sealed record CreateAgentHttpRequest(Guid? ProjectId, string? Name, string? Description);

/// <summary>Body of PUT /api/v1/agents/{agentId}/draft.</summary>
/// <param name="SystemInstructions">System prompt.</param>
/// <param name="ModelAlias">A configured logical alias, or null for the default route.</param>
/// <param name="MaxIterations">Reasoning-loop iteration bound.</param>
/// <param name="MaxContextTokens">Context size bound.</param>
/// <param name="ToolVersionIds">Pinned tool versions (the allow-list); null means none.</param>
public sealed record SaveAgentDraftHttpRequest(
    string? SystemInstructions,
    string? ModelAlias,
    int MaxIterations,
    int MaxContextTokens,
    IReadOnlyList<Guid>? ToolVersionIds);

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
public sealed record SaveToolDraftHttpRequest(
    string? ConnectorType,
    string? OperationConfigJson,
    string? InputSchemaJson,
    string? SideEffect,
    string? CredentialTargetType,
    string? CredentialScopeName);
