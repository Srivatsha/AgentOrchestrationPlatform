// File: CapabilityActionPlanner.cs
// build-capabilities-17b. Turns the capabilities an agent version DECLARED (agents.AgentVersionCapabilities, read by the pinned-agent loader) into the actions the model is offered for ONE
// agent step. It runs inside the agent.invoke activity (never in orchestration code) and reads everything fresh from ids and the run's tenant:
//   * the capability list (types, operations, descriptions, write class, enabled flag) from ref.CapabilityCodes and ref.CapabilityOperations through the cached ICapabilityCatalogReader: DATA, not code;
//   * the declared connection by id in the RUN'S tenant (a missing, foreign, archived or inactive connection is ONE answer, CAPABILITY_CONNECTION_UNAVAILABLE) and its definition's newest
//     Published version, whose engine must be the capability's engine;
//   * the argument shape of a browser or sql operation from the operations catalog (connectors.ConnectorOperations.InputSchema);
//   * for sql, the names and descriptions of the manifest's approved queries, tables and describe operations, and each approved query's declared parameter names and types (bounded, plain identifiers only; never SQL text, a server, a database or a login).
// CODE keeps only the adapters: Browser, Sql and Calculate, and the check that EVERY enabled operation row of a capability maps to an operation its adapter can run (HasEngineOperation). A
// capability with no adapter, or an enabled row with no runnable operation, fails the step with a stable code and a plain sentence, so a row is refused and never silently offered. An operation
// that is switched off (IsEnabled = 0) is simply not offered.
// What the model sees: the action name, the description and a closed input schema. NEVER a connection id, host, login, vault name, Credential asset name or SQL text. A browser type_into action
// of a version that fixed a Credential asset also offers a "field" (username or password) the model may pick; the asset itself stays builder-fixed and is never in the schema.
// Names {capability}_{operation} are checked against the pinned tools' names and the built-in tool names; a collision fails the step (CAPABILITY_ACTION_NAME_COLLISION).

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Builds the per-step capability plan.</summary>
public sealed class CapabilityActionPlanner
{
    /// <summary>The Calculate adapter's only operation key (it has no connector row; it runs in the Expressions engine).</summary>
    public const string CalculateOperationKey = "evaluate";

    private const int MaxListedNames = 50;
    private const int MaxListedDescriptionLength = 200;
    private const int MaxDescriptionLength = 4000;

    private readonly ICapabilityCatalogReader _catalog;
    private readonly IConnectionStore _connections;
    private readonly IConnectorDefinitionStore _definitions;
    private readonly ICapabilityOperationSchemaReader _schemas;
    private readonly ILogger<CapabilityActionPlanner> _logger;

    /// <summary>Creates the planner.</summary>
    /// <param name="catalog">Reads the capability list (cached per process).</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="schemas">Reads connector operation input schemas.</param>
    /// <param name="logger">Logger (codes and ids only; never a name of an asset, a query or a value).</param>
    public CapabilityActionPlanner(ICapabilityCatalogReader catalog, IConnectionStore connections, IConnectorDefinitionStore definitions, ICapabilityOperationSchemaReader schemas, ILogger<CapabilityActionPlanner> logger)
    {
        _catalog = catalog;
        _connections = connections;
        _definitions = definitions;
        _schemas = schemas;
        _logger = logger;
    }

    /// <summary>Tells whether the capability's adapter can run the operation key (the check every enabled row must pass).</summary>
    /// <param name="capabilityKey">The capability key.</param>
    /// <param name="operationKey">The operation key.</param>
    /// <returns>True when the Browser adapter (one of the engine's operations), the Sql adapter (query, read_table, describe_schema) or the Calculate adapter (evaluate) has it.</returns>
    public static bool HasEngineOperation(string capabilityKey, string operationKey) => capabilityKey switch
    {
        CapabilityRegistry.Browser => ConnectorOperationRule.IsBrowser(ConnectorOperationRule.BrowserConnectorType, operationKey),
        CapabilityRegistry.Sql => ConnectorOperationRule.IsRelational(CapabilityRegistry.RelationalConnectorType, operationKey),
        CapabilityRegistry.Calculate => string.Equals(operationKey, CalculateOperationKey, StringComparison.Ordinal),
        _ => false,
    };

    /// <summary>Plans the actions for one agent step.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="declarations">The capabilities the pinned agent version declared; null or empty plans nothing.</param>
    /// <param name="reservedNames">Names the actions may not take: the pinned tools' names and the built-in tool names.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The plan, or a stable code and plain sentence that fails the step.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Nothing declared plans nothing. Otherwise read the capability list (a failed read fails closed with CAPABILITY_CATALOG_UNAVAILABLE).
    /// 2. For each declaration: the capability must be in the list with an adapter; every allowed operation must be in the list; a disabled one is skipped (not offered); an enabled one must map to an operation the adapter can run.
    /// 3. For a connection capability: resolve the connection in the run's tenant (Active, not archived), its definition's newest Published version, and the engine type; one answer for every failure.
    /// 4. Build one action per offered operation: name, description from the list, closed schema from the catalog (sql: the manifest's names), secure text only for browser type_into when the declaration fixed an asset.
    /// 5. Refuse a name that collides with a reserved or another action's name; return the plan.
    /// </remarks>
    public async Task<CapabilityPlanResult> PlanAsync(Guid tenantId, IReadOnlyList<CapabilityDeclaration>? declarations, IReadOnlyCollection<string> reservedNames, CancellationToken cancellationToken)
    {
        if (declarations is null || declarations.Count == 0)
        {
            return CapabilityPlanResult.Ok(CapabilityPlan.Empty);
        }

        CapabilityCatalog catalog;
        try
        {
            catalog = await _catalog.GetAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The capability list could not be read ({FailureType}); no capability action is offered.", ex.GetType().Name);
            return CapabilityPlanResult.Fail(CapabilityActionCodes.CatalogUnavailable, "The capability list could not be read, so this agent's capabilities cannot be used right now.");
        }

        var actions = new List<CapabilityAction>();
        foreach (var declaration in declarations)
        {
            var type = catalog.Find(declaration.CapabilityKey);
            if (type is null || !type.IsAvailable || !CapabilityRegistry.HasAdapter(type.Key))
            {
                return CapabilityPlanResult.Fail(CapabilityActionCodes.NotAvailable, "This agent version uses a capability that this platform cannot run, so the step was not started.");
            }

            var offered = new List<CapabilityOperation>();
            foreach (var key in declaration.AllowedOperations)
            {
                var operation = type.FindOperation(key);
                if (operation is null)
                {
                    return CapabilityPlanResult.Fail(CapabilityActionCodes.NotAvailable, "This agent version allows an operation that is not in the capability list, so the step was not started.");
                }

                if (!operation.IsEnabled)
                {
                    _logger.LogInformation("Capability {Capability} operation {Operation} is switched off; it is not offered.", type.Key, operation.Key);
                    continue;
                }

                if (!HasEngineOperation(type.Key, operation.Key))
                {
                    return CapabilityPlanResult.Fail(CapabilityActionCodes.OperationNotRunnable, "An enabled operation of this capability has no runnable engine operation on this platform, so the step was not started.");
                }

                offered.Add(operation);
            }

            if (offered.Count == 0)
            {
                continue;
            }

            ConnectionTarget? target = null;
            if (type.RequiresConnection)
            {
                target = await ResolveConnectionAsync(tenantId, declaration.ConnectionId, type, cancellationToken).ConfigureAwait(false);
                if (target is null)
                {
                    return CapabilityPlanResult.Fail(CapabilityActionCodes.ConnectionUnavailable, "A connection this agent version uses is not available (missing, archived, not active, or not usable by this capability), so the step was not started.");
                }
            }

            // N1: Browser and Sql always need a connection and a definition version, whatever the list row says (data can never skip the link gate).
            if (target is null && type.Key is CapabilityRegistry.Browser or CapabilityRegistry.Sql)
            {
                return CapabilityPlanResult.Fail(CapabilityActionCodes.ConnectionUnavailable, "A connection this agent version uses is not available (missing, archived, not active, or not usable by this capability), so the step was not started.");
            }

            foreach (var operation in offered)
            {
                var built = await BuildActionAsync(type, operation, declaration, target, cancellationToken).ConfigureAwait(false);
                if (built is null)
                {
                    continue; // a sql operation kind the manifest has no operation for: nothing to offer (logged)
                }

                actions.Add(built);
            }
        }

        var seen = new HashSet<string>(reservedNames, StringComparer.OrdinalIgnoreCase);
        foreach (var action in actions)
        {
            if (!CapabilityActionCodes.IsProviderSafe(action.Name) || !seen.Add(action.Name))
            {
                return CapabilityPlanResult.Fail(CapabilityActionCodes.NameCollision, "A capability action has the same name as a tool of this agent version (or a built-in tool), so the step was not started.");
            }
        }

        return CapabilityPlanResult.Ok(new CapabilityPlan(actions));
    }

    /// <summary>What a connection capability needs from the resolved connection.</summary>
    private sealed record ConnectionTarget(Guid ConnectionId, Guid DefinitionVersionId, string? CredentialTargetType, string? CredentialScopeName, string ManifestJson);

    /// <summary>Resolves the declared connection in the run's tenant, with its definition's newest Published version and the capability's engine.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="connectionId">The declared connection (null is refused).</param>
    /// <param name="type">The capability type (its engine type).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The target, or null for every failure (one answer: no oracle about other tenants).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the connection by id and the run's tenant; null, archived, or no Active revision is refused.
    /// 2. Read the definition's versions and take the newest Published one; read it with its manifest; an archived definition or another engine is refused.
    /// 3. Return the ids, the Active revision's credential pair and the manifest (used only for sql names).
    /// </remarks>
    private async Task<ConnectionTarget?> ResolveConnectionAsync(Guid tenantId, Guid? connectionId, CapabilityType type, CancellationToken cancellationToken)
    {
        if (connectionId is not { } id || id == Guid.Empty)
        {
            return null;
        }

        var detail = await _connections.FindAsync(tenantId, id, cancellationToken).ConfigureAwait(false);
        var revision = detail is not null && !detail.Connection.IsArchived && detail.Connection.ActiveRevisionId is { } activeId
            ? detail.Revisions.FirstOrDefault(r => r.RevisionId == activeId && r.Status == "Active")
            : null;
        if (detail is null || revision is null)
        {
            return null;
        }

        var definition = await _definitions.FindAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
        var published = definition?.Versions.Where(v => v.Status == "Published").OrderByDescending(v => v.VersionNumber).FirstOrDefault();
        if (published is null)
        {
            return null;
        }

        var version = await _definitions.FindVersionAsync(tenantId, published.DefinitionVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || version.DefinitionVersionId == Guid.Empty || version.DefinitionArchived || !string.Equals(version.Engine, type.EngineType, StringComparison.Ordinal))
        {
            return null;
        }

        return new ConnectionTarget(id, version.DefinitionVersionId, revision.CredentialTargetType, revision.CredentialScopeName, version.ManifestJson);
    }

    /// <summary>Builds one action.</summary>
    /// <param name="type">The capability type.</param>
    /// <param name="operation">The operation row (name, description and class come from here).</param>
    /// <param name="declaration">The declaration (connection and fixed secure text asset name).</param>
    /// <param name="target">The resolved connection, or null for calculate.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The action, or null when nothing can be offered for it (sql with no operation of that kind in the manifest).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Browser: the catalog schema of the operation, narrowed by the browser rules (no secure reference, strictSelector targets); type_into with a fixed asset also gets a "field" choice.
    /// 2. Sql: the names of the manifest's operations of the right kind (capped), a closed schema over them (read_table adds the catalog's filter shape).
    /// 3. Calculate: the Expressions adapter's own two-argument schema.
    /// 4. The description comes from the list row; for sql it lists the names and descriptions.
    /// </remarks>
    private async Task<CapabilityAction?> BuildActionAsync(CapabilityType type, CapabilityOperation operation, CapabilityDeclaration declaration, ConnectionTarget? target, CancellationToken cancellationToken)
    {
        var name = CapabilityActionCodes.NameFor(type.Key, operation.Key);
        string schema;
        var description = operation.Description;
        IReadOnlyList<string>? sqlNames = null;
        string? secureAsset = null;
        switch (type.Key)
        {
            case CapabilityRegistry.Browser:
            {
                var catalogSchema = await _schemas.GetInputSchemaAsync(ConnectorOperationRule.BrowserConnectorType, operation.Key, cancellationToken).ConfigureAwait(false);
                if (catalogSchema is null)
                {
                    return null;
                }

                schema = BrowserToolRules.DeriveSchema(catalogSchema, new HashSet<string>(StringComparer.Ordinal));
                if (string.Equals(operation.Key, CapabilityRegistry.TypeIntoOperationKey, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(declaration.SecureTextAssetName))
                {
                    secureAsset = declaration.SecureTextAssetName;
                    schema = WithSecureField(schema);
                    description += " To type the stored login instead of text, give field (username or password) and no text; you never see the value.";
                }

                break;
            }

            case CapabilityRegistry.Sql:
            {
                var kind = RelationalConstants.KindForOperationKey(operation.Key);
                var listed = OperationKeyGuard.ParseOperations(target!.ManifestJson)?.Where(o => string.Equals(o.Kind, kind, StringComparison.Ordinal)).Take(MaxListedNames).ToList() ?? new();
                if (listed.Count == 0)
                {
                    _logger.LogInformation("Capability sql operation {Operation} has no matching operation in the connection's manifest; it is not offered.", operation.Key);
                    return null;
                }

                sqlNames = listed.Select(o => o.Key).ToList();
                string? readTableSchema = null;
                if (string.Equals(operation.Key, RelationalConstants.ReadTableOperationKey, StringComparison.Ordinal))
                {
                    readTableSchema = await _schemas.GetInputSchemaAsync(CapabilityRegistry.RelationalConnectorType, operation.Key, cancellationToken).ConfigureAwait(false);
                }

                schema = SqlSchema(operation.Key, sqlNames, readTableSchema);
                description += " Available names: " + string.Join("; ", listed.Select(o => o.Key + (string.IsNullOrWhiteSpace(o.Description) ? string.Empty : " - " + Truncate(o.Description, MaxListedDescriptionLength)) + ParameterText(o) + ColumnText(o))) + ".";
                break;
            }

            default:
                schema = CalculateSchema;
                break;
        }

        return new CapabilityAction(
            name, Truncate(description, MaxDescriptionLength), schema, type.Key, operation.Key, operation.IsWrite, target?.ConnectionId, target?.DefinitionVersionId,
            target?.CredentialTargetType, target?.CredentialScopeName, secureAsset, sqlNames);
    }

    /// <summary>The Calculate adapter's argument shape: the expression lines and the named input values (the engine's own limits apply on top).</summary>
    private const string CalculateSchema =
        "{\"type\":\"object\",\"additionalProperties\":false,\"properties\":{"
        + "\"expressions\":{\"type\":\"string\",\"description\":\"One line per value: name = expression. Refer to an input value as {{key}}.\"},"
        + "\"values\":{\"type\":\"object\",\"description\":\"Named input values the expressions may refer to as {{key}}.\"}},"
        + "\"required\":[\"expressions\"]}";

    /// <summary>Adds the "field" choice (username or password) to a derived type_into schema; text stays and the two are mutually exclusive at run time.</summary>
    /// <param name="schemaJson">The derived closed schema.</param>
    /// <returns>The schema with a field property.</returns>
    private static string WithSecureField(string schemaJson)
    {
        var node = JsonNode.Parse(schemaJson)!.AsObject();
        var properties = node["properties"]!.AsObject();
        properties["field"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("username", "password"), ["description"] = "Type the stored login's username or password instead of text." };
        if (node["required"] is JsonArray required)
        {
            for (var i = required.Count - 1; i >= 0; i--)
            {
                if (required[i]?.GetValue<string>() == "text")
                {
                    required.RemoveAt(i); // text OR field
                }
            }
        }

        return node.ToJsonString();
    }

    /// <summary>Builds the closed schema of a sql action: the name of an approved query or table, and the operation's own arguments.</summary>
    /// <param name="operationKey">query, read_table or describe_schema.</param>
    /// <param name="names">The names the model may pick.</param>
    /// <param name="readTableCatalogSchema">The catalog's read_table schema (columns, filters, orderBy, limit, offset), or null.</param>
    /// <returns>The schema text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. name: an enum of the manifest names (the model can only pick a name that exists).
    /// 2. query: parameters, a free object whose declared names the engine checks. read_table: the catalog's properties beside the name. describe_schema: the name only.
    /// </remarks>
    private static string SqlSchema(string operationKey, IReadOnlyList<string> names, string? readTableCatalogSchema)
    {
        var properties = new JsonObject { ["name"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()), ["description"] = "The name of the approved item to run." } };
        if (string.Equals(operationKey, RelationalConstants.QueryOperationKey, StringComparison.Ordinal))
        {
            properties["parameters"] = new JsonObject { ["type"] = "object", ["description"] = "Values for the query's declared parameters, by parameter name." };
        }
        else if (string.Equals(operationKey, RelationalConstants.ReadTableOperationKey, StringComparison.Ordinal) && readTableCatalogSchema is not null
            && JsonNode.Parse(readTableCatalogSchema) is JsonObject catalog && catalog["properties"] is JsonObject catalogProperties)
        {
            foreach (var (key, value) in catalogProperties)
            {
                if (!string.Equals(key, "name", StringComparison.Ordinal))
                {
                    properties[key] = value?.DeepClone();
                }
            }
        }

        var schema = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = new JsonArray("name") };
        if (string.Equals(operationKey, RelationalConstants.ReadTableOperationKey, StringComparison.Ordinal) && readTableCatalogSchema is not null
            && JsonNode.Parse(readTableCatalogSchema) is JsonObject withDefs && withDefs["$defs"] is JsonObject defs)
        {
            schema["$defs"] = defs.DeepClone();
        }

        return schema.ToJsonString();
    }

    /// <summary>Lists an approved query's declared parameter names and types for the model (never SQL text, never a value).</summary>
    /// <param name="operation">The manifest operation.</param>
    /// <returns>Text such as " (parameters: id (uuid, required), from (date))", or empty when the operation is not an approved query or declares none.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only approved queries list parameters; take at most MaxListedParameters.
    /// 2. A name or type that is not a plain identifier (letters, digits, underscore, hyphen in a type) is left out, so author text cannot add instructions.
    /// 3. Join as name (type[, required]); the sensitive flag is not shown.
    /// </remarks>
    private static string ParameterText(RelationalOperationSpec operation)
    {
        if (!string.Equals(operation.Kind, RelationalConstants.ApprovedQueryKind, StringComparison.Ordinal) || operation.Parameters is null || operation.Parameters.Count == 0)
        {
            return string.Empty;
        }

        var parts = operation.Parameters
            .Where(p => p.Name is not null && p.Type is not null && PlainName.IsMatch(p.Name) && PlainType.IsMatch(p.Type))
            .Take(MaxListedParameters)
            .Select(p => p.Name + " (" + p.Type + (p.Required ? ", required" : string.Empty) + ")")
            .ToList();
        return parts.Count == 0 ? string.Empty : " (parameters: " + string.Join(", ", parts) + ")";
    }

    private const int MaxListedParameters = 20;

    /// <summary>The most column names listed for one table in the model-facing description (more are shown as "...").</summary>
    private const int MaxListedColumns = RelationalLimits.MaxColumnsInRefusal;

    /// <summary>Lists a read-table operation's declared column names for the model (names only, never types, SQL text, connection, host or login).</summary>
    /// <param name="operation">The manifest operation.</param>
    /// <returns>Text such as " (columns: PoId, PoNumber, ...)", or empty when the operation is not a read-table or declares none.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only read-table operations list columns.
    /// 2. A name that is not a plain identifier is left out, so author text cannot add instructions.
    /// 3. Take at most MaxListedColumns; add "..." when more were declared.
    /// </remarks>
    internal static string ColumnText(RelationalOperationSpec operation)
    {
        if (!string.Equals(operation.Kind, RelationalConstants.ReadTableKind, StringComparison.Ordinal) || operation.Columns is null || operation.Columns.Count == 0)
        {
            return string.Empty;
        }

        var plain = operation.Columns.Where(c => c.Name is not null && PlainName.IsMatch(c.Name)).Select(c => c.Name).ToList();
        if (plain.Count == 0)
        {
            return string.Empty;
        }

        var shown = plain.Take(MaxListedColumns);
        return " (columns: " + string.Join(", ", shown) + (plain.Count > MaxListedColumns ? ", ..." : string.Empty) + ")";
    }
    private static readonly System.Text.RegularExpressions.Regex PlainName = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex PlainType = new("^[a-z][a-z-]{0,15}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Cuts a text to a length (a manifest description is author-written, but the model-facing text is bounded regardless).</summary>
    /// <param name="text">The text.</param>
    /// <param name="max">The longest length.</param>
    /// <returns>The text, cut when longer, with control characters removed.</returns>
    private static string Truncate(string text, int max)
    {
        var clean = new string(text.Where(c => !char.IsControl(c) || c == ' ').ToArray());
        return clean.Length <= max ? clean : clean[..max];
    }
}
