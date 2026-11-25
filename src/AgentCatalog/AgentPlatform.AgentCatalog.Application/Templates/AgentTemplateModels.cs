// File: AgentTemplateModels.cs
// The data shapes of the starter agent templates (build-starter-agents, ADR 0002 sections 2.5 and 6): the shipped template definition, its
// summary and detail views for Agent Hub, the "use template" request and its result. A template holds instructions, schemas, limits and the
// minimum tool set an agent needs; it cannot hold a connection, a credential scope or a secret (no member of these types can carry one), and
// "Use template" always copies it into the caller's tenant as a Draft.

namespace AgentPlatform.AgentCatalog.Application.Templates;

/// <summary>Whether a template can be used now (serialized as its name).</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum AgentTemplateStatus
{
    /// <summary>Every engine the template needs is registered on this platform.</summary>
    Available,

    /// <summary>At least one required engine is not registered yet; the template is listed but cannot be used.</summary>
    Planned,
}

/// <summary>The shipped default limits of a template.</summary>
/// <param name="MaxIterations">Reasoning-loop bound.</param>
/// <param name="MaxContextTokens">Context size bound.</param>
/// <param name="MaxToolCallsPerResponse">Most tool calls in one model response.</param>
/// <param name="MaxToolCallsPerNode">Most tool calls in one agent.invoke node.</param>
public sealed record AgentTemplateLimits(int MaxIterations, int MaxContextTokens, int MaxToolCallsPerResponse, int MaxToolCallsPerNode);

/// <summary>One generic tool a template needs: a connector operation that takes no connection and no credential.</summary>
/// <param name="ToolName">The name the model sees (letters, digits, underscore, hyphen).</param>
/// <param name="ConnectorType">The connector type, for example Documents.</param>
/// <param name="OperationKey">The connector operation, for example read_document.</param>
/// <param name="SideEffect">ReadOnly or Write (templates ship ReadOnly tools only).</param>
/// <param name="Description">What the tool does; the model reads it.</param>
/// <param name="InputSchemaJson">The tool's argument schema as compact JSON text.</param>
public sealed record AgentTemplateTool(string ToolName, string ConnectorType, string OperationKey, string SideEffect, string Description, string InputSchemaJson);

/// <summary>
/// What a template needs from the caller's connections (phase 2): the engine, how many connections, and which operations become the agent's tools. It names no connection:
/// the caller picks the connections when using the template.
/// </summary>
/// <param name="Engine">The engine every chosen connection must belong to, for example Relational or Browser.</param>
/// <param name="MinConnections">Fewest connections the caller must choose (at least 1).</param>
/// <param name="MaxConnections">Most connections the caller may choose.</param>
/// <param name="AllRead">True when every read operation of each connection's published definition becomes a tool (Relational).</param>
/// <param name="Operations">The operation keys that become tools when AllRead is false (Browser); empty when AllRead.</param>
/// <param name="SecureTextOptional">True when the caller may name a Credential asset, which adds the secure username and password type-into tools (Browser).</param>
public sealed record AgentTemplateConnectionTools(string Engine, int MinConnections, int MaxConnections, bool AllRead, IReadOnlyList<string> Operations, bool SecureTextOptional);

/// <summary>A platform-shipped agent template, as loaded from its embedded definition.</summary>
/// <param name="TemplateId">Stable slug, for example document-extractor.</param>
/// <param name="TemplateVersion">Version of the shipped definition (a change to shipped content raises it).</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">One or two sentences for the list.</param>
/// <param name="Purpose">What the agent is for.</param>
/// <param name="Category">Grouping label.</param>
/// <param name="RequiredEngines">Engine ids that must all be registered for the template to be Available; empty means model only.</param>
/// <param name="Instructions">The system instructions copied into the agent draft (empty for a Planned template).</param>
/// <param name="InputSchemaJson">Input contract as compact JSON text, or null (Planned).</param>
/// <param name="OutputSchemaJson">Output contract (the envelope's result member) as compact JSON text, or null (Planned).</param>
/// <param name="Limits">Shipped default limits.</param>
/// <param name="SuggestedModelAlias">A suggested logical model alias, or null for the tenant default route.</param>
/// <param name="MinimumTools">The generic tools the agent needs, none that need a connection.</param>
/// <param name="ConnectionTools">What the template needs from the caller's connections, or null for a template with no connection tools.</param>
/// <param name="ExampleInputJson">A worked example of the input (compact JSON text, valid against the input schema), or null.</param>
public sealed record AgentTemplate(
    string TemplateId,
    int TemplateVersion,
    string Name,
    string Description,
    string Purpose,
    string Category,
    IReadOnlyList<string> RequiredEngines,
    string Instructions,
    string? InputSchemaJson,
    string? OutputSchemaJson,
    AgentTemplateLimits Limits,
    string? SuggestedModelAlias,
    IReadOnlyList<AgentTemplateTool> MinimumTools,
    AgentTemplateConnectionTools? ConnectionTools = null,
    string? ExampleInputJson = null);

/// <summary>One template in the Agent Hub list.</summary>
/// <param name="TemplateId">Stable slug.</param>
/// <param name="TemplateVersion">Shipped version.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Short description.</param>
/// <param name="Category">Grouping label.</param>
/// <param name="Status">Available or Planned, derived from the registered engines.</param>
/// <param name="RequiredEngines">Engines the template needs.</param>
/// <param name="MissingEngines">The required engines that are not registered (empty when Available).</param>
/// <param name="ToolNames">Names of the tools the template needs.</param>
/// <param name="InputSummary">Top-level input property names with their types, or empty.</param>
/// <param name="OutputSummary">Top-level output property names with their types, or empty.</param>
/// <param name="ConnectionTools">What the template needs from the caller's connections (the Console shows its pickers from this), or null.</param>
public sealed record AgentTemplateSummary(
    string TemplateId,
    int TemplateVersion,
    string Name,
    string Description,
    string Category,
    AgentTemplateStatus Status,
    IReadOnlyList<string> RequiredEngines,
    IReadOnlyList<string> MissingEngines,
    IReadOnlyList<string> ToolNames,
    IReadOnlyList<string> InputSummary,
    IReadOnlyList<string> OutputSummary,
    AgentTemplateConnectionTools? ConnectionTools = null);

/// <summary>A template with everything needed to preview it.</summary>
/// <param name="Summary">The list view of the template.</param>
/// <param name="Purpose">What the agent is for.</param>
/// <param name="Instructions">The system instructions that would be copied.</param>
/// <param name="InputSchemaJson">Input contract, or null.</param>
/// <param name="OutputSchemaJson">Output contract, or null.</param>
/// <param name="Limits">Shipped default limits.</param>
/// <param name="SuggestedModelAlias">Suggested alias, or null.</param>
/// <param name="Tools">The tools, with their descriptions and schemas.</param>
/// <param name="ExampleInputJson">A worked example of the input, or null.</param>
public sealed record AgentTemplateDetail(
    AgentTemplateSummary Summary,
    string Purpose,
    string Instructions,
    string? InputSchemaJson,
    string? OutputSchemaJson,
    AgentTemplateLimits Limits,
    string? SuggestedModelAlias,
    IReadOnlyList<AgentTemplateTool> Tools,
    string? ExampleInputJson = null);

/// <summary>What the caller supplies when using a template. Tenant, owner and author are never fields.</summary>
/// <param name="Name">Optional agent name; the template name is used when blank.</param>
/// <param name="ProjectId">The project the agent and any created tool belong to, or null for tenant-wide. The Platform API checks the caller can reach it.</param>
/// <param name="ModelAlias">A configured logical model alias, or null for the template's suggestion, else the tenant default route.</param>
/// <param name="MaxIterations">Override of the template default, or null.</param>
/// <param name="MaxContextTokens">Override of the template default, or null.</param>
/// <param name="MaxToolCallsPerResponse">Override of the template default, or null.</param>
/// <param name="MaxToolCallsPerNode">Override of the template default, or null.</param>
/// <param name="ConnectionIds">The connections whose operations become the agent's tools (templates with connection tools only; null or empty for the others). Each must be an approved connection of the caller's tenant.</param>
/// <param name="CredentialAsset">The NAME of a Credential asset for the secure username and password tools (Web Navigator only), never a value; null for none.</param>
public sealed record UseAgentTemplateRequest(
    string? Name,
    Guid? ProjectId,
    string? ModelAlias,
    int? MaxIterations = null,
    int? MaxContextTokens = null,
    int? MaxToolCallsPerResponse = null,
    int? MaxToolCallsPerNode = null,
    IReadOnlyList<Guid>? ConnectionIds = null,
    string? CredentialAsset = null);

/// <summary>How one template tool was handled by a copy.</summary>
/// <param name="ToolName">The tool's name in the tenant.</param>
/// <param name="ToolId">The tool, or null when it could not be created.</param>
/// <param name="ToolVersionId">The tool version (draft or published), or null.</param>
/// <param name="Outcome">Reused (an existing tenant tool for the operation), Created (a new draft tool) or NotCreated (the caller may not create tools).</param>
/// <param name="Pinned">True when the agent draft pins the tool's published version; false when it still has to be published and added.</param>
/// <param name="ConnectionId">The connection the tool runs over, or null for a generic tool.</param>
public sealed record UsedTemplateTool(string ToolName, Guid? ToolId, Guid? ToolVersionId, string Outcome, bool Pinned, Guid? ConnectionId = null);

/// <summary>The result of using a template.</summary>
/// <param name="AgentId">The new agent.</param>
/// <param name="DraftVersionId">The agent's draft version (never published by this call).</param>
/// <param name="TemplateId">The template used.</param>
/// <param name="TemplateVersion">The template version copied.</param>
/// <param name="Tools">What happened to each tool.</param>
/// <param name="NextSteps">What the caller must do before the agent can run, in order.</param>
public sealed record UseAgentTemplateResult(
    Guid AgentId,
    Guid DraftVersionId,
    string TemplateId,
    int TemplateVersion,
    IReadOnlyList<UsedTemplateTool> Tools,
    IReadOnlyList<string> NextSteps);
