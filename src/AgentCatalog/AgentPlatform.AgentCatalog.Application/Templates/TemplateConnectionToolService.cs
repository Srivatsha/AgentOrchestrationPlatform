// File: TemplateConnectionToolService.cs
// The connection half of "Use template" (build-starter-agents phase 2): a template such as Data Fetcher or Web Navigator is useless without tools over the caller's connections, so
// using one takes connection ids (and, for Web Navigator, the NAME of a Credential asset). This service does the two steps the template service needs, kept apart so that nothing is
// written before everything is checked:
//   * PlanAsync (reads only): validates the connection count against the template's bounds; each connection must exist in the caller's tenant (a missing or foreign one is the same
//     not-found), belong to the template's engine, be approved (an Active revision and a Published definition version), and offer every operation the template needs (Browser
//     operations must have a runtime, ConnectorOperationRule.HasRuntime; Relational takes every read operation of the published manifest); an asset name must pass the tool store's
//     own Credential asset check (ISecureTextAssetCheck) so an unknown or wrongly pointed asset is refused here and not after an agent exists. Refusals carry a stable code.
//   * ApplyAsync (writes): per connection and operation, REUSES an existing non-archived tool visible to the agent's project (tenant-wide tools and the agent's own project's, never
//     another project's) whose version pins the same connection, the same operation and the same fixed secure reference; otherwise creates a DRAFT tool through the existing writers
//     (IConnectionDraftToolService for Relational, IToolCatalogWriter with a DefinitionPin for the browser tools and the two secure type_into tools). Exactly the planned set is
//     attached, never other tools of the connection. Nothing is published here; a draft is reported so the agent's next steps name it.
// No new credential handling: a secure tool carries only {"secureTextRef":{"credentialAsset":"<name>","field":"username|password"}} in the pin's fixed parameters, and the tool store
// checks the asset exactly as for a hand-made tool. Logs carry ids and counts only, never an asset name or value.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Templates;

/// <summary>One operation a template needs over one connection.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="SecureField">username or password for a secure type_into tool; null for a plain tool.</param>
public sealed record PlannedOperation(string Key, string? SecureField);

/// <summary>One approved connection with the operations that become tools.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ConnectionName">Its name (the caller's own; used for tool names).</param>
/// <param name="Engine">The definition's engine.</param>
/// <param name="DefinitionVersionId">The Published definition version the tools pin.</param>
/// <param name="Operations">The planned operations, in order.</param>
public sealed record PlannedConnection(Guid ConnectionId, string ConnectionName, string Engine, Guid DefinitionVersionId, IReadOnlyList<PlannedOperation> Operations);

/// <summary>The validated plan; building it wrote nothing.</summary>
/// <param name="Connections">The connections and their operations (empty for a template without connection tools).</param>
/// <param name="CredentialAsset">The Credential asset NAME, or null.</param>
public sealed record TemplateConnectionPlan(IReadOnlyList<PlannedConnection> Connections, string? CredentialAsset)
{
    /// <summary>How many tools the plan attaches.</summary>
    public int ToolCount => Connections.Sum(c => c.Operations.Count);

    /// <summary>The empty plan of a template that needs no connection.</summary>
    public static TemplateConnectionPlan None { get; } = new(Array.Empty<PlannedConnection>(), null);
}

/// <summary>Plans and applies the connection tools of a template use.</summary>
public interface ITemplateConnectionToolService
{
    /// <summary>Validates the connections (and asset) against the template, reading only.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="template">The template.</param>
    /// <param name="request">The use request (connection ids, credential asset, project).</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The plan; empty for a template without connection tools.</returns>
    /// <exception cref="AgentCatalogValidationException">The count, engine, asset or tool total is wrong (400, stable code).</exception>
    /// <exception cref="AgentCatalogConflictException">A connection is not approved or lacks an operation (409, stable code).</exception>
    /// <exception cref="AgentCatalogNotFoundException">A connection is missing or belongs to another tenant.</exception>
    Task<TemplateConnectionPlan> PlanAsync(Guid tenantId, AgentTemplate template, UseAgentTemplateRequest request, CancellationToken cancellationToken);

    /// <summary>Reuses or creates the planned tools.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="plan">The plan from <see cref="PlanAsync"/>.</param>
    /// <param name="projectId">The agent's project, or null for tenant-wide.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>One outcome per planned operation, in plan order.</returns>
    Task<IReadOnlyList<UsedTemplateTool>> ApplyAsync(Guid tenantId, TemplateConnectionPlan plan, Guid? projectId, CancellationToken cancellationToken);
}

/// <summary>The default <see cref="ITemplateConnectionToolService"/>.</summary>
public sealed class TemplateConnectionToolService : ITemplateConnectionToolService
{
    /// <summary>The most visible tools inspected for reuse in one use (bounds the reads).</summary>
    private const int MaxInspectedTools = 300;

    private const int NameAttempts = 5;

    private readonly IConnectionStore _connections;
    private readonly IConnectorDefinitionStore _definitions;
    private readonly IConnectionDraftToolService _draftTools;
    private readonly IToolCatalogWriter _toolWriter;
    private readonly IToolCatalogReader _toolReader;
    private readonly ISecureTextAssetCheck _assets;
    private readonly AgentCatalogLimits _limits;
    private readonly ILogger<TemplateConnectionToolService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="connections">Reads connections (tenant-filtered).</param>
    /// <param name="definitions">Reads definitions and their published versions.</param>
    /// <param name="draftTools">Creates Relational draft tools (the wizard's own path).</param>
    /// <param name="toolWriter">Creates browser and secure draft tools through the catalog rules.</param>
    /// <param name="toolReader">Reads visible tools for reuse.</param>
    /// <param name="assets">Checks a Credential asset with the tool store's own rule.</param>
    /// <param name="limits">Catalog limits (tools per agent).</param>
    /// <param name="logger">Records plans and uses (ids only).</param>
    public TemplateConnectionToolService(
        IConnectionStore connections, IConnectorDefinitionStore definitions, IConnectionDraftToolService draftTools, IToolCatalogWriter toolWriter,
        IToolCatalogReader toolReader, ISecureTextAssetCheck assets, AgentCatalogLimits limits, ILogger<TemplateConnectionToolService> logger)
    {
        _connections = connections;
        _definitions = definitions;
        _draftTools = draftTools;
        _toolWriter = toolWriter;
        _toolReader = toolReader;
        _assets = assets;
        _limits = limits;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A template without connection tools accepts no connection ids and no asset (400 CONNECTIONS_NOT_ACCEPTED) and plans nothing.
    /// 2. Count the distinct connection ids against the template's bounds (400 CONNECTIONS_REQUIRED, TOO_MANY_CONNECTIONS, DUPLICATE_CONNECTION).
    /// 3. Check the asset name's shape and that the template takes one (400 CREDENTIAL_ASSET_NOT_SUPPORTED, CREDENTIAL_ASSET_INVALID).
    /// 4. For each connection: read it in the tenant (not found otherwise), refuse another engine (400 CONNECTION_ENGINE_MISMATCH), an archived or unapproved one (409 CONNECTION_ARCHIVED,
    ///    CONNECTION_NOT_APPROVED), then work out the operations (409 OPERATION_NOT_AVAILABLE when one is missing, Planned or has no runtime).
    /// 5. With an asset, add the two secure type_into tools and run the asset check for each connection (400 SECURE_TEXT_ASSET_NOT_FOUND or SECURE_TEXT_SCOPE_MISMATCH).
    /// 6. Refuse a plan that attaches more tools than an agent may pin (400 TEMPLATE_TOOL_LIMIT). Nothing has been written.
    /// </remarks>
    public async Task<TemplateConnectionPlan> PlanAsync(Guid tenantId, AgentTemplate template, UseAgentTemplateRequest request, CancellationToken cancellationToken)
    {
        var ids = request.ConnectionIds ?? Array.Empty<Guid>();
        var asset = string.IsNullOrWhiteSpace(request.CredentialAsset) ? null : request.CredentialAsset.Trim();
        var needs = template.ConnectionTools;
        if (needs is null)
        {
            if (ids.Count > 0 || asset is not null)
            {
                throw new AgentCatalogValidationException("CONNECTIONS_NOT_ACCEPTED", $"The template '{template.Name}' does not use connections or a Credential asset.");
            }

            return TemplateConnectionPlan.None;
        }

        if (ids.Distinct().Count() != ids.Count)
        {
            throw new AgentCatalogValidationException("DUPLICATE_CONNECTION", "Each connection can be chosen only once.");
        }

        if (ids.Count < needs.MinConnections)
        {
            throw new AgentCatalogValidationException(
                "CONNECTIONS_REQUIRED", $"The template '{template.Name}' needs at least {needs.MinConnections} approved {needs.Engine} connection(s); none or too few were chosen.");
        }

        if (ids.Count > needs.MaxConnections)
        {
            throw new AgentCatalogValidationException("TOO_MANY_CONNECTIONS", $"The template '{template.Name}' takes at most {needs.MaxConnections} connection(s).");
        }

        if (asset is not null)
        {
            if (!needs.SecureTextOptional)
            {
                throw new AgentCatalogValidationException("CREDENTIAL_ASSET_NOT_SUPPORTED", $"The template '{template.Name}' does not take a Credential asset.");
            }

            if (asset.Length > BrowserToolRules.MaxAssetNameLength || asset.Any(char.IsControl))
            {
                throw new AgentCatalogValidationException("CREDENTIAL_ASSET_INVALID", "The Credential asset name is not valid.");
            }
        }

        var planned = new List<PlannedConnection>();
        foreach (var id in ids)
        {
            planned.Add(await PlanConnectionAsync(tenantId, needs, id, asset, request.ProjectId, cancellationToken).ConfigureAwait(false));
        }

        var plan = new TemplateConnectionPlan(planned, asset);
        if (plan.ToolCount > _limits.MaxToolsPerAgent)
        {
            throw new AgentCatalogValidationException(
                "TEMPLATE_TOOL_LIMIT", $"The chosen connections would attach {plan.ToolCount} tools; an agent can pin at most {_limits.MaxToolsPerAgent}. Choose fewer connections.");
        }

        _logger.LogInformation(
            "Agent templates: planned {ToolCount} connection tools over {ConnectionCount} connection(s) for template {TemplateId} in tenant {TenantId}.",
            plan.ToolCount, planned.Count, template.TemplateId, tenantId);
        return plan;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Index the visible tools once (tenant-wide ones and the agent's own project's; at most 300 inspected) with their versions.
    /// 2. For each connection and planned operation, reuse the matching tool (same connection, operation and fixed secure reference; newest Published version, else newest draft).
    /// 3. Create the rest as drafts: Relational ones in one batch through the wizard's draft tool service, browser and secure ones one by one through the tool writer (a taken name gets a numeric suffix).
    /// 4. A caller without tools.manage gets NotCreated for what could not be created. Return one outcome per planned operation in plan order.
    /// </remarks>
    public async Task<IReadOnlyList<UsedTemplateTool>> ApplyAsync(Guid tenantId, TemplateConnectionPlan plan, Guid? projectId, CancellationToken cancellationToken)
    {
        var results = new List<UsedTemplateTool>();
        if (plan.Connections.Count == 0)
        {
            return results;
        }

        var index = await IndexVisibleToolsAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false);
        foreach (var connection in plan.Connections)
        {
            var outcomes = new UsedTemplateTool?[connection.Operations.Count];
            var missing = new List<int>();
            for (var i = 0; i < connection.Operations.Count; i++)
            {
                outcomes[i] = FindReusable(index, connection, connection.Operations[i], plan.CredentialAsset);
                if (outcomes[i] is null)
                {
                    missing.Add(i);
                }
            }

            if (missing.Count > 0)
            {
                if (string.Equals(connection.Engine, BrowserDefinitionRulesEngine, StringComparison.Ordinal))
                {
                    await CreateBrowserToolsAsync(connection, missing, outcomes, plan.CredentialAsset, projectId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await CreateRelationalToolsAsync(connection, missing, outcomes, projectId, cancellationToken).ConfigureAwait(false);
                }
            }

            results.AddRange(outcomes.Select(o => o!));
        }

        _logger.LogInformation(
            "Agent templates: connection tools applied in tenant {TenantId}: {Reused} reused, {Created} created, {NotCreated} not created.",
            tenantId, results.Count(r => r.Outcome == "Reused"), results.Count(r => r.Outcome == "Created"), results.Count(r => r.Outcome == "NotCreated"));
        return results;
    }

    private const string BrowserDefinitionRulesEngine = "Browser";

    /// <summary>Validates one connection and works out its operations.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="needs">The template's connection block.</param>
    /// <param name="connectionId">The chosen connection.</param>
    /// <param name="asset">The Credential asset name, or null.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>The planned connection.</returns>
    /// <remarks>
    /// Steps: read the connection and its definition in the tenant; check engine, archive state and approval; resolve the operations; add and check the secure tools when an asset is given.
    /// </remarks>
    private async Task<PlannedConnection> PlanConnectionAsync(
        Guid tenantId, AgentTemplateConnectionTools needs, Guid connectionId, string? asset, Guid? projectId, CancellationToken cancellationToken)
    {
        var detail = await _connections.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var definition = await _definitions.FindAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var name = detail.Connection.Name;
        if (!string.Equals(definition.Definition.Engine, needs.Engine, StringComparison.Ordinal))
        {
            throw new AgentCatalogValidationException(
                "CONNECTION_ENGINE_MISMATCH", $"The connection '{name}' is not a {needs.Engine} connection; this template needs {needs.Engine}.");
        }

        if (detail.Connection.IsArchived || definition.Definition.IsArchived)
        {
            throw new AgentCatalogConflictException("CONNECTION_ARCHIVED", $"The connection '{name}' is archived and cannot be used.");
        }

        if (detail.Connection.ActiveRevisionId is null || definition.Definition.LatestPublishedVersionId is not { } versionId)
        {
            throw new AgentCatalogConflictException("CONNECTION_NOT_APPROVED", $"The connection '{name}' is not approved yet: a second person must approve it first.");
        }

        var version = await _definitions.FindVersionAsync(tenantId, versionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var operations = new List<PlannedOperation>();
        if (needs.AllRead)
        {
            foreach (var key in ReadOperationKeys(version.ManifestJson))
            {
                operations.Add(new PlannedOperation(key, null));
            }

            if (operations.Count == 0)
            {
                throw new AgentCatalogConflictException("OPERATION_NOT_AVAILABLE", $"The connection '{name}' has no read operation: add tables or queries to it and approve it again.");
            }
        }
        else
        {
            var declared = DeclaredOperationKeys(version.ManifestJson);
            foreach (var key in needs.Operations)
            {
                var available = string.Equals(needs.Engine, BrowserDefinitionRulesEngine, StringComparison.Ordinal)
                    ? ConnectorOperationRule.HasRuntime(ConnectorOperationRule.BrowserConnectorType, key)
                    : declared.Contains(key);
                if (!available)
                {
                    throw new AgentCatalogConflictException("OPERATION_NOT_AVAILABLE", $"The operation '{key}' is not available on the connection '{name}' (it is missing or has no runtime yet).");
                }

                operations.Add(new PlannedOperation(key, null));
            }
        }

        if (asset is not null)
        {
            if (await _assets.CheckAsync(tenantId, projectId, asset, connectionId, cancellationToken).ConfigureAwait(false) is { } refusal)
            {
                throw new AgentCatalogValidationException(
                    refusal, refusal == BrowserToolRules.ScopeMismatchCode ? BrowserToolRules.ScopeMismatchMessage : BrowserToolRules.AssetNotFoundMessage);
            }

            operations.Add(new PlannedOperation("type_into", "username"));
            operations.Add(new PlannedOperation("type_into", "password"));
        }

        return new PlannedConnection(connectionId, name, definition.Definition.Engine, versionId, operations);
    }

    /// <summary>Reads the keys of the read-only operations of a manifest (an operation with no sideEffect statement counts as read-only: the Relational engine admits nothing else).</summary>
    /// <param name="manifestJson">The published manifest text.</param>
    /// <returns>The keys in manifest order, without duplicates.</returns>
    private static IReadOnlyList<string> ReadOperationKeys(string manifestJson)
    {
        var keys = new List<string>();
        using var document = JsonDocument.Parse(manifestJson);
        if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
        {
            foreach (var operation in operations.EnumerateArray())
            {
                var read = !operation.TryGetProperty("sideEffect", out var side) || string.Equals(side.GetString(), "Read", StringComparison.OrdinalIgnoreCase);
                if (read && operation.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } text && !keys.Contains(text))
                {
                    keys.Add(text);
                }
            }
        }

        return keys;
    }

    /// <summary>Reads every operation key a manifest declares.</summary>
    /// <param name="manifestJson">The published manifest text.</param>
    /// <returns>The set of keys (empty for an engine whose operations live in the catalog, such as Browser).</returns>
    private static HashSet<string> DeclaredOperationKeys(string manifestJson)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(manifestJson);
        if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
        {
            foreach (var operation in operations.EnumerateArray())
            {
                if (operation.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } text)
                {
                    keys.Add(text);
                }
            }
        }

        return keys;
    }

    /// <summary>Loads the tools the agent may reuse, with their versions.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    /// <returns>Each visible tool with its versions (at most 300 tools).</returns>
    /// <remarks>
    /// Steps: list the tenant's non-archived tools; keep tenant-wide ones and the agent's own project's (never another project's, never named in a result); order by name; read the details of at most 300.
    /// </remarks>
    private async Task<IReadOnlyList<ToolDetail>> IndexVisibleToolsAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken)
    {
        var visible = (await _toolReader.ListAsync(tenantId, projectId, cancellationToken).ConfigureAwait(false))
            .Where(t => t.ProjectId is null || t.ProjectId == projectId)
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .Take(MaxInspectedTools)
            .ToList();
        var details = new List<ToolDetail>();
        foreach (var summary in visible)
        {
            if (await _toolReader.GetToolAsync(tenantId, summary.ToolId, cancellationToken).ConfigureAwait(false) is { } detail)
            {
                details.Add(detail);
            }
        }

        return details;
    }

    /// <summary>Finds an existing tool for the operation: same connection, same operation, same fixed secure reference.</summary>
    /// <param name="index">The visible tools.</param>
    /// <param name="connection">The planned connection.</param>
    /// <param name="operation">The planned operation.</param>
    /// <param name="asset">The Credential asset name, or null.</param>
    /// <returns>The reused outcome (pinned when a Published version exists), or null.</returns>
    private static UsedTemplateTool? FindReusable(IReadOnlyList<ToolDetail> index, PlannedConnection connection, PlannedOperation operation, string? asset)
    {
        foreach (var tool in index)
        {
            var matching = tool.Versions
                .Where(v => v.IsDefinitionBacked
                            && v.ConnectionId == connection.ConnectionId
                            && string.Equals(v.DefinitionOperationKey, operation.Key, StringComparison.Ordinal)
                            && SameFixedParameters(v.FixedParametersJson, operation.SecureField, asset))
                .ToList();
            if (matching.Count == 0)
            {
                continue;
            }

            var published = matching.Where(v => v.Status == DefinitionStatus.Published).OrderByDescending(v => v.VersionNumber).FirstOrDefault();
            var chosen = published ?? matching.OrderByDescending(v => v.VersionNumber).First();
            return new UsedTemplateTool(tool.Tool.Name, tool.Tool.ToolId, chosen.ToolVersionId, "Reused", published is not null, connection.ConnectionId);
        }

        return null;
    }

    /// <summary>True when a stored fixed-parameters text is exactly what the template would pin: none for a plain tool, the same secure reference for a secure one.</summary>
    /// <param name="stored">The stored text, or null.</param>
    /// <param name="secureField">username or password, or null for a plain tool.</param>
    /// <param name="asset">The Credential asset name, or null.</param>
    /// <returns>True when they match.</returns>
    private static bool SameFixedParameters(string? stored, string? secureField, string? asset)
    {
        var empty = string.IsNullOrWhiteSpace(stored) || stored.Trim() == "{}";
        if (secureField is null)
        {
            return empty;
        }

        if (empty || asset is null)
        {
            return false;
        }

        try
        {
            return JsonNode.Parse(stored!) is JsonObject root
                && root.Count == 1
                && root[BrowserToolRules.SecureTextRefName] is JsonObject reference
                && reference.Count == 2
                && reference["credentialAsset"]?.GetValue<string>() == asset
                && reference["field"]?.GetValue<string>() == secureField;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Creates draft tools for the missing Relational operations through the wizard's own draft tool service.</summary>
    /// <param name="connection">The planned connection.</param>
    /// <param name="missing">Indexes of the operations still without a tool.</param>
    /// <param name="outcomes">The outcome slots to fill.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <remarks>Steps: one GenerateAsync for the missing keys only; map each created tool back to its slot; a caller without tools.manage gets NotCreated for each.</remarks>
    private async Task CreateRelationalToolsAsync(PlannedConnection connection, List<int> missing, UsedTemplateTool?[] outcomes, Guid? projectId, CancellationToken cancellationToken)
    {
        try
        {
            var created = await _draftTools.GenerateAsync(
                connection.ConnectionId, new DraftToolsRequest(projectId, missing.Select(i => connection.Operations[i].Key).ToList()), cancellationToken).ConfigureAwait(false);
            foreach (var i in missing)
            {
                var tool = created.First(c => c.OperationKey == connection.Operations[i].Key);
                outcomes[i] = new UsedTemplateTool(tool.Name, tool.ToolId, tool.ToolVersionId, "Created", false, connection.ConnectionId);
            }
        }
        catch (AgentCatalogAuthorizationException)
        {
            foreach (var i in missing)
            {
                outcomes[i] = new UsedTemplateTool(connection.Operations[i].Key, null, null, "NotCreated", false, connection.ConnectionId);
            }
        }
    }

    /// <summary>Creates draft browser tools (plain and secure) through the tool writer.</summary>
    /// <param name="connection">The planned connection.</param>
    /// <param name="missing">Indexes of the operations still without a tool.</param>
    /// <param name="outcomes">The outcome slots to fill.</param>
    /// <param name="asset">The Credential asset name, or null.</param>
    /// <param name="projectId">The agent's project, or null.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <remarks>
    /// Steps: for each missing operation build the pin (the secure ones carry only the asset reference in the fixed parameters); create the tool under a free provider-safe name
    /// (a taken name gets the next numeric suffix) and save its Draft version, so the store's own rules and checks apply; a caller without tools.manage gets NotCreated.
    /// </remarks>
    private async Task CreateBrowserToolsAsync(
        PlannedConnection connection, List<int> missing, UsedTemplateTool?[] outcomes, string? asset, Guid? projectId, CancellationToken cancellationToken)
    {
        foreach (var i in missing)
        {
            var operation = connection.Operations[i];
            var fixedJson = operation.SecureField is null || asset is null
                ? null
                : new JsonObject { [BrowserToolRules.SecureTextRefName] = new JsonObject { ["credentialAsset"] = asset, ["field"] = operation.SecureField } }.ToJsonString();
            var nameKey = operation.SecureField is null ? operation.Key : "type_" + operation.SecureField;
            try
            {
                Guid toolId = Guid.Empty;
                var name = string.Empty;
                for (var attempt = 0; attempt < NameAttempts; attempt++)
                {
                    name = ConnectionDraftToolService.ToolName(connection.ConnectionName, nameKey, attempt);
                    try
                    {
                        toolId = await _toolWriter.CreateToolAsync(new CreateToolRequest(projectId, name, Describe(operation)), cancellationToken).ConfigureAwait(false);
                        break;
                    }
                    catch (AgentCatalogConflictException) when (attempt < NameAttempts - 1)
                    {
                        // The name is taken in this tenant (an archived or other project's tool holds it): try the next numbered one.
                    }
                }

                var versionId = await _toolWriter.SaveDraftVersionAsync(
                    toolId,
                    new ToolDraft(
                        ConnectorOperationRule.BrowserConnectorType, "{}", "{}", ToolSideEffect.Write, null, null, operation.Key,
                        new DefinitionPin(connection.DefinitionVersionId, connection.ConnectionId, operation.Key, null, fixedJson)),
                    cancellationToken).ConfigureAwait(false);
                outcomes[i] = new UsedTemplateTool(name, toolId, versionId, "Created", false, connection.ConnectionId);
            }
            catch (AgentCatalogAuthorizationException)
            {
                outcomes[i] = new UsedTemplateTool(nameKey, null, null, "NotCreated", false, connection.ConnectionId);
            }
        }
    }

    /// <summary>The description the model reads for a browser tool.</summary>
    /// <param name="operation">The planned operation.</param>
    /// <returns>A short plain sentence (never a value).</returns>
    private static string Describe(PlannedOperation operation) => operation.SecureField switch
    {
        "username" => "Type the saved user name into the input field you name. The value is never shown to you.",
        "password" => "Type the saved password into the input field you name. The value is never shown to you.",
        _ => operation.Key switch
        {
            "open_browser" => "Open the browser on its start page. Call this first.",
            "navigate_to_url" => "Go to an address inside the sites the connection allows.",
            "click" => "Click an element on the page.",
            "type_into" => "Type the given text into an input field.",
            "get_text" => "Read the text of an element on the page.",
            "extract_table" => "Read a table on the page as rows.",
            "wait_for_element" => "Wait until an element appears on the page.",
            "take_screenshot" => "Take a screenshot of the page as evidence.",
            _ => "Browser step " + operation.Key + ".",
        },
    };
}
