// File: ConnectionService.cs
// IConnectionService: connections and their revisions (build-connector-framework, D4, D11; controls C1, C2, C5, C17 to C23, C27 to C29).
// A connection row holds a name and a description and a pointer to its Active revision. Everything security-relevant (base URL,
// parameters, credential target and scope, record cap) lives on a revision. An edit makes a Draft revision; it takes effect only when a
// different person with connectors.publish activates it (maker-checker, If-Match compared under the connection lock). The service
// never opens a socket: a test request only inserts a row for the Runner to claim (C27). Credential scopes are limited to the
// operator-curated registry.AllowedCredentialScopes list (C23); no API adds one.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Connections, revisions and test requests.</summary>
public interface IConnectionService
{
    /// <summary>Creates a connection with its first Draft revision. Needs connectors.manage.</summary>
    Task<ConnectionCreated> CreateAsync(Guid definitionId, string name, string? description, ConnectionRevisionContent content, CancellationToken cancellationToken);

    /// <summary>Lists connections. Needs agents.view; archived ones also need connectors.manage.</summary>
    Task<IReadOnlyList<ConnectionSummary>> ListAsync(Guid? definitionId, bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Reads a connection with its revisions. Needs agents.view.</summary>
    Task<ConnectionDetail> GetAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Edits the name and description only (never a security field). Needs connectors.manage.</summary>
    Task UpdateDetailsAsync(Guid connectionId, string name, string? description, CancellationToken cancellationToken);

    /// <summary>Saves a Draft revision. Needs connectors.manage.</summary>
    Task<Guid> SaveDraftRevisionAsync(Guid connectionId, ConnectionRevisionContent content, CancellationToken cancellationToken);

    /// <summary>Activates a revision: connectors.publish, If-Match, a caller who did not author it.</summary>
    Task ActivateRevisionAsync(Guid revisionId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <summary>Reads one revision (for its ETag). Needs agents.view. Missing and foreign are the same not-found.</summary>
    Task<ConnectionRevisionRecord> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken);

    /// <summary>Discards the Draft revision. Needs connectors.manage.</summary>
    Task DiscardDraftAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Kill switch: archives the connection. Needs connectors.manage.</summary>
    Task ArchiveAsync(Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Requests a reachability test (a row for the Runner). Needs connectors.manage. Never contacts the data source.</summary>
    Task<ConnectionTestRecord> RequestTestAsync(Guid connectionId, Guid? revisionId, CancellationToken cancellationToken);

    /// <summary>Reads a test's result. Needs agents.view.</summary>
    Task<ConnectionTestRecord> GetTestAsync(Guid connectionId, Guid testId, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectionService"/>.</summary>
public sealed class ConnectionService : IConnectionService
{
    private readonly IConnectionStore _store;
    private readonly BaseUrlPolicy _baseUrlPolicy;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ConnectionService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence.</param>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    public ConnectionService(IConnectionStore store, BaseUrlPolicy baseUrlPolicy, CatalogCallerGuard guard, ILogger<ConnectionService> logger)
    {
        _store = store;
        _baseUrlPolicy = baseUrlPolicy;
        _guard = guard;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; check name and description.
    /// 2. The definition must exist in the caller's tenant and not be archived (same not-found otherwise); its newest version's parameters schema is read.
    /// 3. Validate the revision content: base URL (C21), parameters against the schema (C22, C9), credential pair and scope (C23), cap (C34).
    /// 4. Insert the connection and its first Draft revision (the caller is the author); a taken name is a conflict.
    /// </remarks>
    public async Task<ConnectionCreated> CreateAsync(Guid definitionId, string name, string? description, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        CheckName(name, description);
        var schemaVersion = await _store.FindSchemaVersionAsync(tenantId, definitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var normalized = await ValidateContentAsync(schemaVersion.ManifestJson, content, cancellationToken).ConfigureAwait(false);
        var created = await _store.InsertAsync(tenantId, userId, definitionId, name.Trim(), description ?? string.Empty, normalized, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: connection {ConnectionId} created by {UserId} in tenant {TenantId}.", created.ConnectionId, userId, tenantId);
        return created;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ConnectionSummary>> ListAsync(Guid? definitionId, bool includeArchived, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        if (includeArchived)
        {
            await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        }

        return await _store.ListAsync(tenantId, definitionId, includeArchived, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ConnectionDetail> GetAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _store.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc />
    public async Task UpdateDetailsAsync(Guid connectionId, string name, string? description, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        CheckName(name, description);
        await _store.UpdateDetailsAsync(tenantId, connectionId, name.Trim(), description ?? string.Empty, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: connection {ConnectionId} renamed by {UserId} in tenant {TenantId}.", connectionId, userId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; the connection must exist in the caller's tenant.
    /// 2. Validate the content as on create, against the connection's definition's newest version.
    /// 3. The store updates the one Draft (the caller becomes its author) or inserts the next revision number.
    /// </remarks>
    public async Task<Guid> SaveDraftRevisionAsync(Guid connectionId, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var detail = await _store.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var schemaVersion = await _store.FindSchemaVersionAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var normalized = await ValidateContentAsync(schemaVersion.ManifestJson, content, cancellationToken).ConfigureAwait(false);
        var revisionId = await _store.SaveDraftRevisionAsync(tenantId, connectionId, userId, normalized, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: draft revision {RevisionId} of connection {ConnectionId} saved by {UserId} in tenant {TenantId}.", revisionId, connectionId, userId, tenantId);
        return revisionId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish; parse If-Match (missing 428, malformed 400).
    /// 2. Read the revision (tenant filtered) and its definition's schema; check the scope list for the revision's pair.
    /// 3. The store locks the connection, compares the token under the lock (stale 409), and calls back with the locked draft.
    /// 4. In the callback: re-validate the content, then refuse the author (403 MAKER_CHECKER).
    /// 5. The store supersedes the old Active revision, activates this one and moves ActiveRevisionId in one transaction.
    /// </remarks>
    public async Task ActivateRevisionAsync(Guid revisionId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var revision = await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var detail = await _store.FindAsync(tenantId, revision.ConnectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var schemaVersion = await _store.FindSchemaVersionAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var scopeAllowed = revision.CredentialScopeName is null
            || await _store.IsScopeAllowedAsync(revision.CredentialTargetType!, revision.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ActivateRevisionAsync(tenantId, revisionId, userId, expected, locked =>
            {
                // The archived check is NOT repeated here on the connection read before the lock (that copy can be stale): the store locks the connection row
                // (UPDLOCK, HOLDLOCK) and refuses an archived connection inside that same lock, before this callback runs (S15).
                var details = CheckContent(
                    schemaVersion.ManifestJson,
                    new ConnectionRevisionContent(locked.BaseUrl, locked.ParametersJson, locked.CredentialTargetType, locked.CredentialScopeName, locked.MaxRecordsPerCall),
                    scopeAllowed);
                if (details.Count > 0)
                {
                    throw new AgentCatalogValidationException("CONNECTION_INVALID", details);
                }

                if (locked.AuthoredBy == userId)
                {
                    throw new ConnectorMakerCheckerException("The author of this revision cannot activate it: a different person with connectors.publish must review and activate it.");
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectorMakerCheckerException)
        {
            _logger.LogWarning("Connectors: maker-checker refused activation of revision {RevisionId} by {UserId} in tenant {TenantId}.", revisionId, userId, tenantId);
            throw;
        }

        _logger.LogInformation("Connectors: revision {RevisionId} of connection {ConnectionId} activated by {UserId} in tenant {TenantId}.", revisionId, revision.ConnectionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task<ConnectionRevisionRecord> GetRevisionAsync(Guid revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _store.FindRevisionAsync(tenantId, revisionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc />
    public async Task DiscardDraftAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _store.DiscardDraftAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: draft revision of connection {ConnectionId} discarded by {UserId} in tenant {TenantId}.", connectionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task ArchiveAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _store.ArchiveAsync(tenantId, connectionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: connection {ConnectionId} archived by {UserId} in tenant {TenantId}.", connectionId, userId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; take tenant and user from the caller (RequestedBy is never a body field, C1).
    /// 2. The store inserts a Pending row holding ids only: 429 above 10 requests per tenant per minute, 409 while a test is open.
    /// 3. Nothing else happens here: this host never calls the data source or the Credential Broker (C27). The Runner claims the row.
    /// </remarks>
    public async Task<ConnectionTestRecord> RequestTestAsync(Guid connectionId, Guid? revisionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var test = await _store.InsertTestAsync(tenantId, userId, connectionId, revisionId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: test {TestId} requested for connection {ConnectionId} by {UserId} in tenant {TenantId}.", test.TestId, connectionId, userId, tenantId);
        return test;
    }

    /// <inheritdoc />
    public async Task<ConnectionTestRecord> GetTestAsync(Guid connectionId, Guid testId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _store.FindTestAsync(tenantId, connectionId, testId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <summary>Validates and normalises revision content; throws a coded validation exception with masked paths.</summary>
    private async Task<ConnectionRevisionContent> ValidateContentAsync(string manifestJson, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        var scopeAllowed = content.CredentialScopeName is null || content.CredentialTargetType is null
            || await _store.IsScopeAllowedAsync(content.CredentialTargetType, content.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var details = CheckContent(manifestJson, content, scopeAllowed);
        if (details.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", details);
        }

        return content with
        {
            BaseUrl = content.BaseUrl.Trim(),
            ParametersJson = string.IsNullOrWhiteSpace(content.ParametersJson) ? "{}" : content.ParametersJson,
            MaxRecordsPerCall = content.MaxRecordsPerCall ?? ConnectorLimits.MaxRecordsPerCall,
            CredentialTargetType = string.IsNullOrWhiteSpace(content.CredentialTargetType) ? null : content.CredentialTargetType.Trim(),
            CredentialScopeName = string.IsNullOrWhiteSpace(content.CredentialScopeName) ? null : content.CredentialScopeName.Trim(),
        };
    }

    /// <summary>Checks revision content against the rules C21, C22, C23 and C34 without any I/O.</summary>
    /// <param name="manifestJson">The definition version whose connection-parameters schema applies.</param>
    /// <param name="content">The content.</param>
    /// <param name="scopeAllowed">Whether the credential pair is on the platform list (read by the caller).</param>
    /// <returns>The problems, empty when valid.</returns>
    private List<ValidationDetail> CheckContent(string manifestJson, ConnectionRevisionContent content, bool scopeAllowed)
    {
        var details = new List<ValidationDetail>();
        var isBrowser = string.Equals(ReadEngine(manifestJson), AgentPlatform.AgentToolkit.Application.Manifests.BrowserDefinitionRules.EngineType, StringComparison.Ordinal);
        if (BaseUrlRule.Check(content.BaseUrl ?? string.Empty, _baseUrlPolicy) is { } urlProblem)
        {
            details.Add(new ValidationDetail(urlProblem.Code, "$.baseUrl", urlProblem.Message));
        }

        var parameters = string.IsNullOrWhiteSpace(content.ParametersJson) ? "{}" : content.ParametersJson;
        if (parameters.Length > 100_000)
        {
            details.Add(new ValidationDetail("PARAMETERS_TOO_LARGE", "$.parameters", "The parameters must be at most 100 K characters."));
        }
        else
        {
            var schema = ReadParametersSchema(manifestJson);
            details.AddRange(ConnectionParameterEvaluator.Validate(schema, parameters).Select(e => new ValidationDetail(e.Code, "$.parameters" + e.Path[1..], e.Message)));
            if (isBrowser)
            {
                // The generic evaluator does not walk array items; the Browser rules check the host list and the booleans (BE-C32).
                details.AddRange(AgentPlatform.AgentToolkit.Application.Manifests.BrowserDefinitionRules.ValidateParameters(parameters).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)));
            }
        }

        var hasTarget = !string.IsNullOrWhiteSpace(content.CredentialTargetType);
        var hasScope = !string.IsNullOrWhiteSpace(content.CredentialScopeName);
        if (hasTarget != hasScope)
        {
            details.Add(new ValidationDetail("CREDENTIAL_PAIR", "$.credentialScopeName", "The credential target type and scope name must both be set or both be omitted."));
        }
        else if (hasTarget)
        {
            var expectedTarget = isBrowser ? AgentPlatform.AgentToolkit.Application.Manifests.BrowserDefinitionRules.CredentialTargetType : CredentialPointerRule.HttpApiTargetType;
            if (!string.Equals(content.CredentialTargetType!.Trim(), expectedTarget, StringComparison.Ordinal))
            {
                details.Add(new ValidationDetail("CREDENTIAL_TARGET_INVALID", "$.credentialTargetType", $"The credential target type must be the one of the definition's engine ({expectedTarget})."));
            }

            if (!CredentialPointerRule.IsValidScopeName(content.CredentialScopeName!.Trim()))
            {
                details.Add(new ValidationDetail("CREDENTIAL_SCOPE_INVALID", "$.credentialScopeName", AgentPlatform.AgentCatalog.Domain.Rules.CredentialScopeNameRule.Description));
            }
            else if (!scopeAllowed)
            {
                details.Add(new ValidationDetail("CREDENTIAL_SCOPE_NOT_ALLOWED", "$.credentialScopeName", "That credential scope is not on this platform's allowed list."));
            }
        }

        if (content.MaxRecordsPerCall is { } cap && cap is < 1 or > ConnectorLimits.MaxRecordsPerCall)
        {
            details.Add(new ValidationDetail("MAX_RECORDS_INVALID", "$.maxRecordsPerCall", "maxRecordsPerCall must be from 1 to 1,000."));
        }

        return details;
    }

    /// <summary>Reads the engine name out of a stored manifest (empty when it has none).</summary>
    private static string ReadEngine(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson);
        return document.RootElement.TryGetProperty("engine", out var engine) && engine.ValueKind == JsonValueKind.String ? engine.GetString() ?? string.Empty : string.Empty;
    }

    /// <summary>Reads the connection-parameters schema out of a stored manifest (a closed empty object when it declares none).</summary>
    private static string ReadParametersSchema(string manifestJson)
    {
        using var document = JsonDocument.Parse(manifestJson);
        return document.RootElement.TryGetProperty("connectionParameters", out var schema) && schema.ValueKind == JsonValueKind.Object
            ? schema.GetRawText()
            : "{\"type\":\"object\",\"additionalProperties\":false}";
    }

    /// <summary>Checks a connection's name and description.</summary>
    private static void CheckName(string name, string? description)
    {
        var details = new List<ValidationDetail>();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
        {
            details.Add(new ValidationDetail("NAME_INVALID", "$.name", "The name must be 1 to 200 characters."));
        }

        if ((description ?? string.Empty).Length > ConnectorLimits.MaxDescription)
        {
            details.Add(new ValidationDetail("DESCRIPTION_INVALID", "$.description", "The description must be at most 2,000 characters."));
        }

        if (details.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", details);
        }
    }
}
