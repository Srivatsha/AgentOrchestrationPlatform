// File: AgentTemplateContracts.cs
// The HTTP request body of POST /api/v1/agent-templates/{templateId}/use (build-starter-agents). Tenant, owner and author are not fields: they come
// from the validated caller. Every member is optional; an omitted limit means the template's default, lowered to the tenant maximum.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Body of POST /api/v1/agent-templates/{templateId}/use.</summary>
/// <param name="Name">Agent name; the template's name when blank.</param>
/// <param name="ProjectId">Project for the agent (and a tool the copy creates is tenant-wide), or null for tenant-wide.</param>
/// <param name="ModelAlias">Configured logical model alias, or null for the tenant default route.</param>
/// <param name="MaxIterations">Override of the template's iteration limit.</param>
/// <param name="MaxContextTokens">Override of the template's context limit.</param>
/// <param name="MaxToolCallsPerResponse">Override of the per-response tool-call cap.</param>
/// <param name="MaxToolCallsPerNode">Override of the per-node tool-call cap.</param>
/// <param name="ConnectionIds">Connections whose operations become the agent's tools (Data Fetcher: one to five Relational; Web Navigator: exactly one Browser). Each must be an approved connection of the caller's tenant.</param>
/// <param name="CredentialAsset">The NAME of a Credential asset for the secure sign-in tools (Web Navigator only); never a value.</param>
public sealed record UseAgentTemplateHttpRequest(
    string? Name,
    Guid? ProjectId,
    string? ModelAlias,
    int? MaxIterations,
    int? MaxContextTokens,
    int? MaxToolCallsPerResponse,
    int? MaxToolCallsPerNode,
    IReadOnlyList<Guid>? ConnectionIds = null,
    string? CredentialAsset = null);
