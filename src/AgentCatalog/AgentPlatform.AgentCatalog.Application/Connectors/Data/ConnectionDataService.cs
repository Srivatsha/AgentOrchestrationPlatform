// File: ConnectionDataService.cs
// The Platform API's data routes of a relational connection (build-project-connections-b D1, D3, D5; slice B3a). The connection's OWNED Relational definition holds its data items as
// operations: tables, views and indexed views are readTable operations, queries are approvedQuery operations. Every save builds the NEXT DRAFT manifest = (the Draft version, else the latest
// Published one) with the one change, validates it with the shared validators (the Relational manifest parser with the read-only statement validator, the same ones a wizard save uses), and
// saves it through IConnectionWizardStore.SaveDraftAsync in ONE transaction: the caller becomes a contributor (so cannot approve), a Draft revision copying the Active one is created when none
// exists (details and login unchanged), a Pending submission is superseded by the SQL triggers exactly as a Settings-tab save does, and the store applies the SE-B10 key rule under the definition
// lock. Editing a key that is in ANY ever-published version saves the query under a NEW key (<base>_2, ...) and removes the old key in the same Draft (D5). The status of an item is computed
// (approved, draft, waitingForApproval, removedWhenApproved). SQL text and reads-from names are shown only to connectors.manage and connectors.publish holders (SE-B14). The check route is
// pure: no database, a per-user in-memory rate limit. Nothing here connects to a customer database, logs SQL, or audits SQL or values (the controller audits keys and counts only).
// Tenant and user come only from the validated caller; a foreign or missing connection is the same 404.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Data;

/// <summary>Implements <see cref="IConnectionDataService"/>.</summary>
public sealed class ConnectionDataService : IConnectionDataService
{
    private static readonly AllowListStatementValidator Statements = new();

    private readonly IConnectionDataStore _data;
    private readonly IConnectionWizardStore _wizard;
    private readonly IRelationalDetailsStore _details;
    private readonly IRelationalJobStore _jobs;
    private readonly IRegisteredEngineSource _engines;
    private readonly EngineManifestValidator _validator;
    private readonly CatalogCallerGuard _guard;
    private readonly QueryCheckRateLimiter _limiter;
    private readonly ILogger<ConnectionDataService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="data">Reads the connection, its versions and submissions.</param>
    /// <param name="wizard">The transactional Draft save (contributors, supersession, SE-B10 under the lock).</param>
    /// <param name="details">Reads the typed details of the revision a save copies.</param>
    /// <param name="jobs">Reads the proposal of a Completed Discover job.</param>
    /// <param name="engines">The registered engines (C7).</param>
    /// <param name="validator">The shared manifest validator.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="limiter">The per-user query check limit.</param>
    /// <param name="logger">Log (ids only; never SQL).</param>
    public ConnectionDataService(
        IConnectionDataStore data, IConnectionWizardStore wizard, IRelationalDetailsStore details, IRelationalJobStore jobs, IRegisteredEngineSource engines, EngineManifestValidator validator,
        CatalogCallerGuard guard, QueryCheckRateLimiter limiter, ILogger<ConnectionDataService> logger)
    {
        _data = data;
        _wizard = wizard;
        _details = details;
        _jobs = jobs;
        _engines = engines;
        _validator = validator;
        _guard = guard;
        _limiter = limiter;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. agents.view; read the state (foreign or missing is the one 404); a connection that is not relational is 409 NOT_RELATIONAL.
    /// 2. Whether the caller may see SQL: connectors.manage or connectors.publish.
    /// 3. Items = the operations of the latest Published version and of the Draft version, merged by key; the status follows D1.
    /// 4. canEdit = connectors.manage and owned and not archived; owned = the definition's owner is this connection.
    /// </remarks>
    public async Task<DataItemsView> ListAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var state = await ReadRelationalAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var manage = await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var showSql = manage || await _guard.HoldsAsync(tenantId, userId, CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var owned = state.OwnerConnectionId == state.ConnectionId;

        var published = LatestPublished(state);
        var draft = state.Versions.FirstOrDefault(v => v.Status == "Draft");
        var publishedItems = published is null ? new List<ParsedItem>() : ReadItems(published.ManifestJson);
        var draftItems = draft is null ? null : ReadItems(draft.ManifestJson);
        var covered = state.LatestSubmission is { Status: "Pending" } pending && draft is not null && pending.DefinitionVersionId == draft.DefinitionVersionId;

        var items = new List<DataItemView>();
        var publishedKeys = new HashSet<string>(publishedItems.Select(i => i.Key), StringComparer.Ordinal);
        foreach (var item in publishedItems)
        {
            var status = draftItems is null || draftItems.Any(d => d.Key == item.Key) ? "approved" : "removedWhenApproved";
            items.Add(ToView(item, status, showSql));
        }

        foreach (var item in draftItems ?? new List<ParsedItem>())
        {
            if (!publishedKeys.Contains(item.Key))
            {
                items.Add(ToView(item, covered ? "waitingForApproval" : "draft", showSql));
            }
        }

        return new DataItemsView(
            items, manage && owned && !state.Archived, owned, state.LatestSubmission is { } s ? new DataSubmissionView(s.SubmissionId, s.Status) : null);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; count the check against the caller's limit (429 CHECK_RATE_LIMITED). No database is read.
    /// 2. Find the @names with the lexer; declare the given parameters, or every found name as text when none were given.
    /// 3. Run the statement validator; the answer carries the code, position, fixed message, found inputs and (accepted only) reads-from. The query text is never echoed.
    /// </remarks>
    public async Task<QueryCheckView> CheckAsync(Guid connectionId, QueryCheckRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        _limiter.Hit(tenantId, userId);
        var sql = request?.Sql ?? string.Empty;
        var inputs = AllowListStatementValidator.FindInputNames(sql);
        var declarations = request?.Parameters is { } given
            ? given.Where(p => p.Name is not null).Select(p => new RelationalParameterDeclaration(p.Name!, p.Type ?? "string", p.Sensitive ?? false)).ToList()
            : inputs.Select(n => new RelationalParameterDeclaration(n, "string")).ToList();
        if (sql.Length > RelationalLimits.MaxTemplateCharacters)
        {
            return new QueryCheckView(false, "SQL_TOO_LONG", RelationalLimits.MaxTemplateCharacters, QueryCheckMessages.For("SQL_TOO_LONG"), inputs, Array.Empty<string>());
        }

        var verdict = Statements.Validate(sql, declarations, Array.Empty<RelationalColumnDeclaration>());
        return verdict.IsAccepted
            ? new QueryCheckView(true, null, null, null, inputs, verdict.ReadsFrom)
            : new QueryCheckView(false, verdict.Code, verdict.Position, QueryCheckMessages.For(verdict.Code), inputs, Array.Empty<string>());
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; the state must be writable (404 miss, 409 CONNECTION_ARCHIVED, 409 DEFINITION_NOT_OWNED).
    /// 2. Build the query operation from the request; with no key derive a new unique key from the name; with a key: a Draft-only query is replaced in place, a key that is in any ever-published
    ///    version is removed and the query saved under the next free key (D5); an unknown key is the 404.
    /// 3. Run the statement validator first for its specific code (400 QUERY_INVALID, never the SQL), then the shared manifest validator on the whole next Draft.
    /// 4. Save through the wizard store (the SE-B10 key rule runs there under the definition lock).
    /// </remarks>
    public async Task<DataSaveResult> SaveQueryAsync(Guid connectionId, SaveQueryRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var state = await RequireWritableAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (request is null)
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new("SQL_REQUIRED", "$.sql", QueryCheckMessages.For("SQL_REQUIRED")) });
        }

        var (root, ops) = NextDraft(state);
        var taken = AllKeys(state, ops);
        var everPublished = PublishedKeys(state);
        CheckStatement(request.Sql ?? string.Empty, request.Parameters, request.Columns);

        string key;
        string action;
        string? replaced = null;
        int? position = null;
        if (string.IsNullOrWhiteSpace(request.Key))
        {
            key = DeriveKey(request.DisplayName, taken);
            action = "query-saved";
        }
        else
        {
            var existing = IndexOf(ops, request.Key);
            if (existing < 0 || OperationKind(ops[existing]) != RelationalConstants.ApprovedQueryKind)
            {
                throw new AgentCatalogNotFoundException();
            }

            action = "query-replaced";
            if (everPublished.Contains(request.Key))
            {
                key = NextKey(request.Key, taken);
                replaced = request.Key;
                ops.RemoveAt(existing);
            }
            else
            {
                key = request.Key;
                position = existing;
                ops.RemoveAt(existing);
            }
        }

        var node = BuildQueryOperation(key, request);
        if (position is { } at)
        {
            ops.Insert(at, node);
        }
        else
        {
            ops.Add(node);
        }

        var result = await SaveAsync(tenantId, userId, state, root, ops, action, replaced is null ? new[] { key } : new[] { key, replaced }, replaced, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; writable state; at least one key (400 DISCOVERY_SELECTION_INVALID).
    /// 2. Read the Completed Discover job of THIS connection (the same 400 for a job that is foreign, missing, not Completed or not a Discover); take each ticked key from its proposal (an unknown key is the same 400).
    /// 3. An object the Draft already holds is left alone; a key that is taken anywhere in the definition's history gets a numeric suffix; nothing is ever dropped.
    /// 4. When nothing was added answer saved=false without writing; otherwise save the next Draft.
    /// </remarks>
    public async Task<DataSaveResult> AddTablesAsync(Guid connectionId, AddTablesRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var state = await RequireWritableAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (request?.JobId is not { } jobId || request.Keys is not { Count: > 0 } keys)
        {
            throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
        }

        var row = await _jobs.ReadAsync(tenantId, connectionId, jobId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.Kind != RelationalJobKinds.Introspection || row.Status != "Completed" || row.ProposalJson is null)
        {
            throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
        }

        JsonArray proposed;
        try
        {
            proposed = JsonNode.Parse(row.ProposalJson)?["operations"] as JsonArray ?? new JsonArray();
        }
        catch (JsonException)
        {
            throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
        }

        var (root, ops) = NextDraft(state);
        var taken = AllKeys(state, ops);
        var present = ops.OfType<JsonObject>().Where(o => OperationKind(o) == RelationalConstants.ReadTableKind).Select(ObjectName).Where(n => n is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = new List<string>();
        foreach (var wanted in keys.Distinct(StringComparer.Ordinal))
        {
            var candidate = proposed.OfType<JsonObject>().FirstOrDefault(o => (string?)o["key"] == wanted && OperationKind(o) == RelationalConstants.ReadTableKind)
                ?? throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
            var name = ObjectName(candidate);
            if (name is null || !present.Add(name))
            {
                continue;
            }

            var copy = (JsonObject)candidate.DeepClone();
            var key = taken.Contains(wanted) ? NextKey(wanted, taken) : wanted;
            copy["key"] = key;
            taken.Add(key);
            ops.Add(copy);
            added.Add(key);
        }

        if (added.Count == 0)
        {
            return new DataSaveResult(connectionId, null, null, "items-added", added, CountItems(ops), false);
        }

        return await SaveAsync(tenantId, userId, state, root, ops, "items-added", added, null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; writable state; the key must be a data item of the next Draft (else the 404).
    /// 2. Removing the last readTable or approvedQuery is 400 DATA_ITEM_REQUIRED.
    /// 3. Save the next Draft without it; the item stays usable until the Draft is approved (D1).
    /// </remarks>
    public async Task<DataSaveResult> RemoveItemAsync(Guid connectionId, string key, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var state = await RequireWritableAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        var (root, ops) = NextDraft(state);
        var index = IndexOf(ops, key);
        if (index < 0 || OperationKind(ops[index]) is not (RelationalConstants.ReadTableKind or RelationalConstants.ApprovedQueryKind))
        {
            throw new AgentCatalogNotFoundException();
        }

        ops.RemoveAt(index);
        if (CountItems(ops) == 0)
        {
            throw new AgentCatalogValidationException("DATA_ITEM_REQUIRED", "A connection needs at least one table, view or query.");
        }

        return await SaveAsync(tenantId, userId, state, root, ops, "item-removed", new[] { key }, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Validates the next Draft manifest and saves it through the wizard store.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The caller (becomes a contributor).</param>
    /// <param name="state">The connection state.</param>
    /// <param name="root">The manifest object.</param>
    /// <param name="ops">Its operations array (already changed).</param>
    /// <param name="action">The audit action word.</param>
    /// <param name="keys">The keys the change added or removed.</param>
    /// <param name="replacedKey">The old key of a replaced published query, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The save result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the whole manifest with the shared validator (400 QUERY_INVALID with codes and masked paths, never SQL).
    /// 2. Read the details of the revision whose content a save copies (Draft, else Active); none is 409 NO_DETAILS.
    /// 3. Save in ONE transaction; the store applies the SE-B10 key rule (400 OPERATION_KEY_REUSED) and the DEFINITION_NOT_OWNED guard again under its locks.
    /// </remarks>
    private async Task<DataSaveResult> SaveAsync(
        Guid tenantId, Guid userId, ConnectionDataState state, JsonObject root, JsonArray ops, string action, IReadOnlyList<string> keys, string? replacedKey, CancellationToken cancellationToken)
    {
        root["operations"] = ops;
        var manifest = root.ToJsonString();
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var verdict = _validator.Validate(manifest, engines, state.Engine, state.Provider);
        if (!verdict.IsValid)
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", verdict.Errors.Take(100).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)).ToList());
        }

        if (state.ContentRevisionId is not { } revisionId || state.Content is null)
        {
            throw new AgentCatalogConflictException("NO_DETAILS", "Save the connection details first.");
        }

        var details = await _details.ReadAsync(tenantId, state.ConnectionId, revisionId, cancellationToken).ConfigureAwait(false)
            ?? throw new AgentCatalogConflictException("NO_DETAILS", "Save the connection details first.");
        var saved = await _wizard.SaveDraftAsync(
            tenantId, userId, new WizardSaveCommand(state.ConnectionId, state.Name, state.Description, null, state.Engine, state.Provider, manifest, state.Content, details), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Connection data: {Action} on connection {ConnectionId} (revision {RevisionId}, definition version {DefinitionVersionId}) by {UserId} in tenant {TenantId}.",
            action, saved.ConnectionId, saved.RevisionId, saved.DefinitionVersionId, userId, tenantId);
        return new DataSaveResult(saved.ConnectionId, saved.RevisionId, saved.DefinitionVersionId, action, keys, CountItems(ops), true, replacedKey);
    }

    /// <summary>Reads the state and requires a relational connection.</summary>
    /// <remarks>Steps: read by tenant and connection (a miss is the one 404); a definition of another engine is 409 NOT_RELATIONAL.</remarks>
    private async Task<ConnectionDataState> ReadRelationalAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var state = await _data.ReadAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (!string.Equals(state.Engine, RelationalConstants.EngineType, StringComparison.Ordinal))
        {
            throw new AgentCatalogConflictException("NOT_RELATIONAL", "This connection is not a SQL Server connection.");
        }

        return state;
    }

    /// <summary>Reads the state and requires that a write is allowed.</summary>
    /// <remarks>Steps: relational (404, 409); not archived (409 CONNECTION_ARCHIVED); the definition is owned by this connection (409 DEFINITION_NOT_OWNED).</remarks>
    private async Task<ConnectionDataState> RequireWritableAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        var state = await ReadRelationalAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (state.Archived)
        {
            throw new AgentCatalogConflictException("CONNECTION_ARCHIVED", "The connection is archived.");
        }

        if (state.OwnerConnectionId != state.ConnectionId)
        {
            throw new AgentCatalogConflictException("DEFINITION_NOT_OWNED", "This connection uses a shared definition that the wizard did not create: edit it through the definition routes.");
        }

        return state;
    }

    /// <summary>The latest Published version (else the latest Deprecated one), or null.</summary>
    private static DataVersionState? LatestPublished(ConnectionDataState state) =>
        state.Versions.Where(v => v.Status == "Published").OrderByDescending(v => v.VersionNumber).FirstOrDefault()
        ?? state.Versions.Where(v => v.Status == "Deprecated").OrderByDescending(v => v.VersionNumber).FirstOrDefault();

    /// <summary>Builds the base of the next Draft: the Draft version's manifest, else the latest Published one (409 NO_MANIFEST when neither exists).</summary>
    private static (JsonObject Root, JsonArray Operations) NextDraft(ConnectionDataState state)
    {
        var source = state.Versions.FirstOrDefault(v => v.Status == "Draft") ?? LatestPublished(state)
            ?? throw new AgentCatalogConflictException("NO_MANIFEST", "The connection has no data definition yet.");
        try
        {
            var root = JsonNode.Parse(source.ManifestJson) as JsonObject ?? throw new AgentCatalogConflictException("NO_MANIFEST", "The connection has no data definition yet.");
            var ops = root["operations"] as JsonArray ?? new JsonArray();
            root.Remove("operations");
            return (root, ops);
        }
        catch (JsonException)
        {
            throw new AgentCatalogConflictException("NO_MANIFEST", "The connection has no data definition yet.");
        }
    }

    /// <summary>Every operation key of every version plus the working array (a key is unique across the whole history).</summary>
    private static HashSet<string> AllKeys(ConnectionDataState state, JsonArray ops)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var version in state.Versions)
        {
            foreach (var item in ReadKeys(version.ManifestJson))
            {
                keys.Add(item);
            }
        }

        foreach (var op in ops.OfType<JsonObject>())
        {
            if ((string?)op["key"] is { } k)
            {
                keys.Add(k);
            }
        }

        return keys;
    }

    /// <summary>The keys of every version that was ever published.</summary>
    private static HashSet<string> PublishedKeys(ConnectionDataState state) =>
        state.Versions.Where(v => v.EverPublished).SelectMany(v => ReadKeys(v.ManifestJson)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Reads the keys of a manifest's operations (empty for text that is not a manifest).</summary>
    private static IEnumerable<string> ReadKeys(string manifestJson)
    {
        try
        {
            return (JsonNode.Parse(manifestJson)?["operations"] as JsonArray)?.OfType<JsonObject>().Select(o => (string?)o["key"]).Where(k => k is not null).Select(k => k!).ToList() ?? new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }

    /// <summary>The index of an operation by key, or -1.</summary>
    private static int IndexOf(JsonArray ops, string key)
    {
        for (var i = 0; i < ops.Count; i++)
        {
            if (ops[i] is JsonObject o && (string?)o["key"] == key)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>The kind text of an operation node.</summary>
    private static string? OperationKind(JsonNode? node) => (node as JsonObject)?["kind"]?.GetValue<string>();

    /// <summary>schema.name of a readTable node, or null.</summary>
    private static string? ObjectName(JsonObject op) =>
        op["object"] is JsonObject o && (string?)o["schema"] is { } schema && (string?)o["name"] is { } name ? schema + "." + name : null;

    /// <summary>How many data items (readTable and approvedQuery) the operations hold.</summary>
    private static int CountItems(JsonArray ops) =>
        ops.OfType<JsonObject>().Count(o => OperationKind(o) is RelationalConstants.ReadTableKind or RelationalConstants.ApprovedQueryKind);

    /// <summary>Derives a unique operation key (^[a-z][a-z0-9_]{0,63}$) from a display name.</summary>
    /// <param name="displayName">The name.</param>
    /// <param name="taken">Every key used anywhere in the definition's history (updated by the caller).</param>
    /// <returns>The key.</returns>
    /// <remarks>Steps: lower-case letters and digits kept, every other run becomes one underscore; trim underscores; an empty or digit-led result gets a prefix; cut to 56 characters; add _2, _3, ... until unused.</remarks>
    public static string DeriveKey(string? displayName, ISet<string> taken)
    {
        var slug = new StringBuilder();
        foreach (var c in (displayName ?? string.Empty).ToLowerInvariant())
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '_')
            {
                slug.Append('_');
            }
        }

        var text = slug.ToString().Trim('_');
        if (text.Length == 0)
        {
            text = "query";
        }
        else if (text[0] is >= '0' and <= '9')
        {
            text = "q_" + text;
        }

        text = (text.Length > 56 ? text[..56] : text).TrimEnd('_');
        return Unused(text, taken, 1);
    }

    /// <summary>The next free key for a replaced published key: <c>&lt;base&gt;_2</c> (a trailing _N is replaced, not stacked).</summary>
    /// <param name="oldKey">The published key.</param>
    /// <param name="taken">Every key used anywhere in the definition's history.</param>
    /// <returns>The new key.</returns>
    public static string NextKey(string oldKey, ISet<string> taken)
    {
        var cut = oldKey.LastIndexOf('_');
        var stem = cut > 0 && cut < oldKey.Length - 1 && oldKey[(cut + 1)..].All(char.IsAsciiDigit) ? oldKey[..cut] : oldKey;
        stem = (stem.Length > 56 ? stem[..56] : stem).TrimEnd('_');
        return Unused(stem, taken, 2);
    }

    /// <summary>Finds the first unused key: the stem itself (first = 1) or the stem with _N from first.</summary>
    private static string Unused(string stem, ISet<string> taken, int first)
    {
        var candidate = first == 1 ? stem : stem + "_" + first;
        for (var n = Math.Max(first, 2); taken.Contains(candidate); n++)
        {
            candidate = stem + "_" + n;
        }

        return candidate;
    }

    /// <summary>Runs the statement validator for its specific code and throws 400 QUERY_INVALID (never the SQL) when it refuses.</summary>
    private static void CheckStatement(string sql, IReadOnlyList<QueryParameterInput>? parameters, IReadOnlyList<QueryColumnInput>? columns)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new("SQL_REQUIRED", "$.sql", "The query is required.") });
        }

        if (sql.Length > RelationalLimits.MaxTemplateCharacters)
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new("SQL_TOO_LONG", "$.sql", QueryCheckMessages.For("SQL_TOO_LONG")) });
        }

        var declarations = (parameters ?? Array.Empty<QueryParameterInput>()).Where(p => p.Name is not null).Select(p => new RelationalParameterDeclaration(p.Name!, p.Type ?? "string", p.Sensitive ?? false)).ToList();
        var verdict = Statements.Validate(sql, declarations, Array.Empty<RelationalColumnDeclaration>());
        if (!verdict.IsAccepted)
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new(verdict.Code ?? RelationalErrorCodes.QueryNotReadOnly, "$.sql", QueryCheckMessages.For(verdict.Code)) });
        }
    }

    /// <summary>Builds the approvedQuery operation node from a request.</summary>
    private static JsonObject BuildQueryOperation(string key, SaveQueryRequest request)
    {
        var node = new JsonObject
        {
            ["key"] = key,
            ["displayName"] = request.DisplayName ?? string.Empty,
            ["description"] = request.Description ?? string.Empty,
            ["kind"] = RelationalConstants.ApprovedQueryKind,
            ["sql"] = request.Sql,
        };
        var parameters = new JsonArray();
        foreach (var p in request.Parameters ?? Array.Empty<QueryParameterInput>())
        {
            var o = new JsonObject { ["name"] = p.Name, ["type"] = p.Type, ["required"] = p.Required ?? false };
            if (p.MaxLength is { } max)
            {
                o["maxLength"] = max;
            }

            if (p.Precision is { } precision)
            {
                o["precision"] = precision;
            }

            if (p.Scale is { } scale)
            {
                o["scale"] = scale;
            }

            if (p.Sensitive == true)
            {
                o["sensitive"] = true;
            }

            parameters.Add(o);
        }

        node["parameters"] = parameters;
        var columns = new JsonArray();
        foreach (var c in request.Columns ?? Array.Empty<QueryColumnInput>())
        {
            var o = new JsonObject { ["name"] = c.Name, ["type"] = c.Type };
            if (c.Sensitive == true)
            {
                o["sensitive"] = true;
            }

            columns.Add(o);
        }

        node["columns"] = columns;
        if (request.Limit is { } limit)
        {
            node["limit"] = limit;
        }

        if (request.TimeoutSeconds is { } timeout)
        {
            node["timeoutSeconds"] = timeout;
        }

        return node;
    }

    /// <summary>One data item read from a manifest operation.</summary>
    private sealed record ParsedItem(
        string Key, string DisplayName, string Description, string Kind, string? SchemaObject, string? Sql, IReadOnlyList<DataItemInput> Inputs, IReadOnlyList<DataItemColumn> Columns);

    /// <summary>Reads the data items (readTable and approvedQuery operations) of a manifest; unreadable text yields none.</summary>
    private static List<ParsedItem> ReadItems(string manifestJson)
    {
        var items = new List<ParsedItem>();
        try
        {
            if (JsonNode.Parse(manifestJson)?["operations"] is not JsonArray operations)
            {
                return items;
            }

            foreach (var op in operations.OfType<JsonObject>())
            {
                var kind = OperationKind(op);
                if ((string?)op["key"] is not { Length: > 0 } key || kind is not (RelationalConstants.ReadTableKind or RelationalConstants.ApprovedQueryKind))
                {
                    continue;
                }

                var inputs = (op["parameters"] as JsonArray)?.OfType<JsonObject>()
                    .Select(p => new DataItemInput((string?)p["name"] ?? string.Empty, (string?)p["type"] ?? "string", p["required"]?.GetValue<bool>() ?? false, p["sensitive"]?.GetValue<bool>() ?? false)).ToList()
                    ?? new List<DataItemInput>();
                var columns = (op["columns"] as JsonArray)?.OfType<JsonObject>()
                    .Select(c => new DataItemColumn((string?)c["name"] ?? string.Empty, (string?)c["type"] ?? string.Empty, c["sensitive"]?.GetValue<bool>() ?? false)).ToList()
                    ?? new List<DataItemColumn>();
                var isQuery = kind == RelationalConstants.ApprovedQueryKind;
                items.Add(new ParsedItem(
                    key, (string?)op["displayName"] ?? key, (string?)op["description"] ?? string.Empty, isQuery ? "query" : KindOf((string?)op["objectKind"]),
                    isQuery ? null : ObjectName(op), isQuery ? (string?)op["sql"] : null, inputs, columns));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return new List<ParsedItem>();
        }

        return items;
    }

    /// <summary>Maps an objectKind to the wire kind; a readTable without one is tableOrView.</summary>
    private static string KindOf(string? objectKind) => objectKind switch
    {
        "table" => "table",
        "view" => "view",
        "indexedView" => "indexedView",
        "materializedView" => "materializedView",
        _ => "tableOrView",
    };

    /// <summary>Maps a parsed item to the view; SQL and reads-from only when the caller may see them (SE-B14).</summary>
    private static DataItemView ToView(ParsedItem item, string status, bool showSql)
    {
        IReadOnlyList<string>? reads = null;
        if (showSql)
        {
            reads = item.Sql is { } sql
                ? Statements.Validate(sql, item.Inputs.Select(i => new RelationalParameterDeclaration(i.Name, i.Type, i.Sensitive)).ToList(), Array.Empty<RelationalColumnDeclaration>()).ReadsFrom
                : item.SchemaObject is { } so ? new[] { so } : Array.Empty<string>();
        }

        return new DataItemView(item.Key, item.DisplayName, item.Description, item.Kind, item.SchemaObject, reads, item.Inputs, item.Columns, showSql ? item.Sql : null, status);
    }
}

/// <summary>Fixed text per statement-check code: never the query, never a token.</summary>
public static class QueryCheckMessages
{
    /// <summary>Gets the fixed text of a code.</summary>
    /// <param name="code">The validator's stable code (null gives the generic text).</param>
    /// <returns>Plain-language text.</returns>
    public static string For(string? code) => code switch
    {
        "QUERY_NOT_READ_ONLY" => "The query must be one statement that only reads data (a single SELECT with the allowed words).",
        "COMMENT_NOT_ALLOWED" => "Comments are not allowed in a query.",
        "PARAMETER_NOT_DECLARED" => "Every @input in the query must be declared with a type.",
        "PARAMETER_UNUSED" => "Every declared input must be used in the query.",
        "SQL_TOO_LONG" => "The query is longer than 8,000 characters.",
        "SQL_REQUIRED" => "The query is required.",
        _ => "The query is not within the allowed grammar.",
    };
}
