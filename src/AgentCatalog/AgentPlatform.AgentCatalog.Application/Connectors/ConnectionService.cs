// File: ConnectionService.cs
// IConnectionService: connections and their revisions (build-connector-framework, D4, D11; controls C1, C2, C5, C17 to C23, C27 to C29).
// A connection row holds a name and a description and a pointer to its Active revision. Everything security-relevant (base URL,
// parameters, credential target and scope, record cap) lives on a revision. An edit makes a Draft revision; it takes effect only when a
// different person with connectors.publish activates it (maker-checker, If-Match compared under the connection lock). The service
// never opens a socket: a test request only inserts a row for the Runner to claim (C27). Credential scopes are limited to the
// operator-curated registry.AllowedCredentialScopes list (C23) or a scope the caller's own tenant registered by adding a login (security.TenantCredentialScopes; owner decision 2026-11-25, supersedes "no API adds one").

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.CredentialHosts.Domain;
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

    /// <summary>
    /// build-connection-wizard: requests a reachability test or a credentialed TEST REQUEST (GET or HEAD of a validated path under the base URL) of a Draft or Active revision.
    /// Needs connectors.manage. Never contacts the data source or the Broker; the Runner decides whether the credential may be used.
    /// </summary>
    Task<ConnectionTestRecord> RequestConnectionTestAsync(Guid connectionId, ConnectionTestRequest request, CancellationToken cancellationToken);

    /// <summary>Reads a test's result. Needs agents.view.</summary>
    Task<ConnectionTestRecord> GetTestAsync(Guid connectionId, Guid testId, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectionService"/>.</summary>
public sealed class ConnectionService : IConnectionService
{
    private readonly IConnectionStore _store;
    private readonly ConnectionContentChecker _checker;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ConnectionService> _logger;
    private readonly IConnectorTestAudit? _testAudit;
    private readonly ICredentialHostPolicy? _hostPolicy;
    private readonly IConnectionWizardAudit? _discoveryAudit;
    private readonly ICredentialLoginMarkerReader? _markers;
    private readonly IApprovalPolicy? _approvals;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence.</param>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    /// <param name="testAudit">Writes the platform audit record of every test request and refusal (build-connection-wizard W14). Null (hosts that do not compose the platform audit) refuses a test request that needs one: see <see cref="RequestConnectionTestAsync"/>.</param>
    /// <param name="hostPolicy">The destination binding rule, used only for the advisory "will the credential be used" answer recorded in the audit. Null records "Unknown".</param>
    /// <param name="discoveryAudit">Writes connectors.discovery.requested for a sample request (kind SampleRequest, host only). Null skips it.</param>
    /// <param name="markers">Reads the "login replaced" marker of a revision's credential pair (SE-L01). Null leaves the marker fields empty.</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    public ConnectionService(
        IConnectionStore store, BaseUrlPolicy baseUrlPolicy, CatalogCallerGuard guard, ILogger<ConnectionService> logger,
        IConnectorTestAudit? testAudit = null, ICredentialHostPolicy? hostPolicy = null, IConnectionWizardAudit? discoveryAudit = null, ICredentialLoginMarkerReader? markers = null,
        IApprovalPolicy? approvals = null)
    {
        _approvals = approvals;
        _markers = markers;
        _discoveryAudit = discoveryAudit;
        _store = store;
        _checker = new ConnectionContentChecker(baseUrlPolicy);
        _guard = guard;
        _logger = logger;
        _testAudit = testAudit;
        _hostPolicy = hostPolicy;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; check name and description.
    /// 2. The definition must exist in the caller's tenant and not be archived (same not-found otherwise); its newest version's parameters schema is read. A Relational definition is refused
    ///    (409 USE_CONNECTION_WIZARD, WB-F03): a SQL Server connection is created only through the connection wizard, which writes its typed details and goes through the one approval.
    /// 3. Validate the revision content: base URL (C21), parameters against the schema (C22, C9), credential pair and scope (C23), cap (C34).
    /// 4. Insert the connection and its first Draft revision (the caller is the author); a taken name is a conflict.
    /// </remarks>
    public async Task<ConnectionCreated> CreateAsync(Guid definitionId, string name, string? description, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        CheckName(name, description);
        var schemaVersion = await _store.FindSchemaVersionAsync(tenantId, definitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        RefuseRelational(schemaVersion);
        var normalized = await ValidateContentAsync(tenantId, schemaVersion.ManifestJson, content, cancellationToken).ConfigureAwait(false);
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
    /// <remarks>
    /// Steps:
    /// 1. Require agents.view; read the connection in the caller's tenant (missing is the same not-found).
    /// 2. SE-L01: for each revision with a credential pair, read the pair's "login replaced" marker (when and by whom, display name only) and attach it to that revision.
    /// </remarks>
    public async Task<ConnectionDetail> GetAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var detail = await _store.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (_markers is null)
        {
            return detail;
        }

        var revisions = new List<ConnectionRevisionRecord>(detail.Revisions.Count);
        foreach (var revision in detail.Revisions)
        {
            if (revision.CredentialTargetType is { } target && revision.CredentialScopeName is { } scope
                && await _markers.FindAsync(tenantId, target, scope, cancellationToken).ConfigureAwait(false) is { } marker)
            {
                revisions.Add(revision with { LoginReplacedAt = marker.ReplacedAt, LoginReplacedByName = marker.ReplacedByName });
            }
            else
            {
                revisions.Add(revision);
            }
        }

        return detail with { Revisions = revisions };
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
        RefuseRelational(schemaVersion);
        var normalized = await ValidateContentAsync(tenantId, schemaVersion.ManifestJson, content, cancellationToken).ConfigureAwait(false);
        var revisionId = await _store.SaveDraftRevisionAsync(tenantId, connectionId, userId, normalized, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: draft revision {RevisionId} of connection {ConnectionId} saved by {UserId} in tenant {TenantId}.", revisionId, connectionId, userId, tenantId);
        return revisionId;
    }

    /// <summary>Refuses a Relational definition on the legacy routes (WB-F03): 409 USE_CONNECTION_WIZARD with fixed text.</summary>
    /// <param name="schemaVersion">The connection's definition version (its Engine is the definition's engine type).</param>
    /// <exception cref="AgentCatalogConflictException">The definition is a Relational one.</exception>
    /// <remarks>Steps: compare the engine ordinally with Relational; throw the stable code. The legacy checker validates an HTTP base URL and a credential pair only, so it must never accept a SQL Server connection.</remarks>
    private static void RefuseRelational(DefinitionVersionRecord schemaVersion)
    {
        if (string.Equals(schemaVersion.Engine, "Relational", StringComparison.Ordinal))
        {
            throw new AgentCatalogConflictException("USE_CONNECTION_WIZARD", "A SQL Server connection is created and changed in the connection wizard, not through these routes.");
        }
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
        RefuseRelational(schemaVersion); // WB-F03: a SQL Server connection is activated only by the wizard's approval bundle (details check, details hash, second person).
        // build-connection-wizard (5.5 point 7): a connection whose definition the wizard generated is activated ONLY by the approval of its submission.
        if (schemaVersion.OwnerConnectionId == revision.ConnectionId)
        {
            throw new AgentCatalogConflictException("USE_CONNECTION_APPROVAL", "This connection is approved as a whole: a second person approves its submission, which publishes its definition and activates this revision.");
        }

        var scopeAllowed = revision.CredentialScopeName is null
            || await _store.IsScopeAllowedAsync(tenantId, revision.CredentialTargetType!, revision.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.ActivateRevisionAsync(tenantId, revisionId, userId, expected, locked =>
            {
                // The archived check is NOT repeated here on the connection read before the lock (that copy can be stale): the store locks the connection row
                // (UPDLOCK, HOLDLOCK) and refuses an archived connection inside that same lock, before this callback runs (S15).
                var details = _checker.Check(
                    schemaVersion.ManifestJson,
                    new ConnectionRevisionContent(locked.BaseUrl, locked.ParametersJson, locked.CredentialTargetType, locked.CredentialScopeName, locked.MaxRecordsPerCall),
                    scopeAllowed);
                if (details.Count > 0)
                {
                    throw new AgentCatalogValidationException("CONNECTION_INVALID", details);
                }

                // The one approval rule (build-simple-approvals): the author is refused only while the tenant requires a second person.
                if (_approvals.JudgeOrStrict(requireSecondPerson, userId, new[] { locked.AuthoredBy }) == ApprovalVerdict.Refused)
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
    /// <remarks>
    /// Steps (connection-wizard.md section 5.3, controls W11 and W14):
    /// 1. Require connectors.manage; tenant and requester come from the caller (never the body, C1).
    /// 2. The kind is reachability, testRequest or sampleRequest (else 400 TEST_KIND_INVALID); the method is GET (the default) or HEAD, else 400 TEST_METHOD_NOT_ALLOWED.
    ///    A sampleRequest names a pasted URL that must be under the Draft revision's base URL (400 SAMPLE_URL_NOT_UNDER_BASE_URL); only the path below it is kept, validated like a test path.
    /// 3. For testRequest the path is required and must pass <see cref="TestRequestPathRule"/> including the manifest's credential parameter name (400 TEST_PATH_INVALID, no echo);
    ///    when the connection's definition version cannot be read the path is refused too (WA-F05, fail closed). Every refusal is audited Denied with its code (best effort); a refused
    ///    sample request also writes connectors.discovery.requested Denied, host only (WA-F06).
    /// 4. Work out, for the audit only, whether the credential WILL be used (advisory host decision for the kind's purpose), then write the REQUIRED Granted audit record under a
    ///    pre-generated test id BEFORE the row exists (WA-F09): if it cannot be written nothing is inserted.
    /// 5. The store inserts the Pending row under the connection lock and the tenant applock: one open test per connection (409), 10 per tenant per minute (429), plus 10 per
    ///    requesting user per rolling 10 minutes and 20 per connection per rolling hour (429 TEST_RATE_LIMITED); those refusals follow the Granted record with a Denied record.
    /// </remarks>
    public async Task<ConnectionTestRecord> RequestConnectionTestAsync(Guid connectionId, ConnectionTestRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "reachability" => "Reachability",
            "testrequest" => "TestRequest",
            "samplerequest" => "SampleRequest",
            "browseropen" => "BrowserOpen",
            _ => null,
        };
        string? method = null;
        string? path = null;
        string? refusal = null;
        string? sampleHost = null;
        ConnectionDetail? detail = null;
        if (kind is null)
        {
            refusal = "TEST_KIND_INVALID";
        }
        else if (!(string.IsNullOrEmpty(request.Method) || request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) || request.Method.Equals("HEAD", StringComparison.OrdinalIgnoreCase)))
        {
            refusal = "TEST_METHOD_NOT_ALLOWED";
        }
        else
        {
            // One read serves every kind: the revision to test is resolved here (as the store resolves it) so the REQUIRED audit record can be written BEFORE any row is inserted (WA-F09).
            detail = await _store.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            if (kind == "TestRequest")
            {
                method = string.IsNullOrEmpty(request.Method) ? "GET" : request.Method.ToUpperInvariant();
                path = request.Path;
                var schema = await _store.FindSchemaVersionAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
                // WA-F05: with no readable definition version the path cannot be checked against the credential parameter name, so it is refused (fail closed).
                if (schema is null || TestRequestPathRule.Check(path, CredentialParameterName(schema.ManifestJson)) is not null)
                {
                    refusal = TestRequestPathRule.InvalidCode;
                }
            }
            else if (kind == "SampleRequest")
            {
                // build-connection-wizard W15: the pasted URL must be under the Draft revision's base URL; only the validated path and query below it is stored (never the URL).
                method = string.IsNullOrEmpty(request.Method) ? "GET" : request.Method.ToUpperInvariant();
                var sampleRevision = request.RevisionId is { } named
                    ? detail.Revisions.FirstOrDefault(r => r.RevisionId == named)
                    : detail.Revisions.FirstOrDefault(r => r.Status == "Draft") ?? detail.Revisions.FirstOrDefault(r => r.Status == "Active");
                if (sampleRevision is null || sampleRevision.Status is not ("Draft" or "Active"))
                {
                    throw new AgentCatalogNotFoundException();
                }

                request = request with { RevisionId = sampleRevision.RevisionId };
                sampleHost = HostOf(sampleRevision);
                path = SampleUrlRule.Split(request.Url, sampleRevision.BaseUrl);
                if (path is null)
                {
                    refusal = SampleUrlRule.NotUnderBaseUrlCode;
                }
                else
                {
                    var schema = await _store.FindSchemaVersionAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
                    if (schema is null || TestRequestPathRule.Check(path, CredentialParameterName(schema.ManifestJson)) is not null)
                    {
                        refusal = TestRequestPathRule.InvalidCode;
                    }
                }
            }
            else if (kind == "BrowserOpen")
            {
                // build-browser-connection-wizard A2: only a Browser connection opens a start page; no submission is needed because no credential is used. The engine is read from the definition version in force.
                var schema = await _store.FindSchemaVersionAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false);
                if (schema is null || !string.Equals(ConnectionContentChecker.ReadEngine(schema.ManifestJson), BrowserDefinitionRules.EngineType, StringComparison.Ordinal))
                {
                    refusal = "TEST_KIND_INVALID";
                }
            }
            else
            {
                method = string.IsNullOrEmpty(request.Method) ? null : request.Method.ToUpperInvariant();
            }
        }

        if (refusal is not null)
        {
            await AuditTestAsync(new ConnectorTestAuditEvent(false, refusal, tenantId, connectionId, request.RevisionId, null, request.Kind ?? string.Empty, null, null), required: false, cancellationToken).ConfigureAwait(false);
            await DiscoveryDeniedAsync(kind, refusal, tenantId, connectionId, request.RevisionId, sampleHost, cancellationToken).ConfigureAwait(false);
            throw refusal == "TEST_METHOD_NOT_ALLOWED"
                ? new AgentCatalogValidationException(refusal, "A test uses GET (the default) or HEAD only.")
                : refusal == SampleUrlRule.NotUnderBaseUrlCode
                    ? new AgentCatalogValidationException(refusal, "The sample URL must be a link under the connection's base URL.")
                    : refusal == TestRequestPathRule.InvalidCode
                        ? new AgentCatalogValidationException(refusal, kind == "SampleRequest"
                            ? "Remove credentials from the URL and pick a credential instead; use a plain URL under the base URL."
                            : "The test request path is not acceptable: use a plain path under the base URL, no credentials in it.")
                        : new AgentCatalogValidationException(refusal, kind == "BrowserOpen"
                            ? "Open start page is only for a Browser connection."
                            : "The test kind must be reachability, testRequest or sampleRequest.");
        }

        var revision = ResolveRevision(detail!, request.RevisionId);
        var testId = Guid.NewGuid();
        var (revisionState, expected) = await AdvisoryCredentialModeAsync(tenantId, revision, kind!, path, cancellationToken).ConfigureAwait(false);
        // WA-F09: the REQUIRED Granted record is written BEFORE the row exists. If it cannot be written nothing is inserted; a crash after it can over-record, never under-record.
        await AuditTestAsync(new ConnectorTestAuditEvent(true, null, tenantId, connectionId, revision.RevisionId, testId, kind!, revisionState, expected), required: true, cancellationToken).ConfigureAwait(false);
        if (kind == "SampleRequest" && _discoveryAudit is not null)
        {
            // The sample request is also a DISCOVERY request: record it (kind, connection, test id, host and port only; never the path or query).
            await _discoveryAudit.RecordAsync(
                new WizardAuditEvent(WizardAuditAction.DiscoveryRequested, WizardAuditOutcome.Granted, null, tenantId, connectionId, revision.RevisionId, JobId: testId, Kind: "SampleRequest", Host: HostOf(revision)),
                required: true, cancellationToken).ConfigureAwait(false);
        }

        ConnectionTestRecord test;
        try
        {
            test = await _store.InsertTestAsync(tenantId, userId, connectionId, revision.RevisionId, new ConnectionTestSpec(kind!, method, path, testId), cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectorRateLimitedException ex)
        {
            await AuditTestAsync(new ConnectorTestAuditEvent(false, ex.Code ?? "TEST_RATE_LIMITED", tenantId, connectionId, revision.RevisionId, testId, kind!, null, null), required: false, cancellationToken).ConfigureAwait(false);
            await DiscoveryDeniedAsync(kind, ex.Code ?? "TEST_RATE_LIMITED", tenantId, connectionId, revision.RevisionId, HostOf(revision), cancellationToken).ConfigureAwait(false);
            throw;
        }
        catch (AgentCatalogConflictException)
        {
            await AuditTestAsync(new ConnectorTestAuditEvent(false, "TEST_ALREADY_OPEN", tenantId, connectionId, revision.RevisionId, testId, kind!, null, null), required: false, cancellationToken).ConfigureAwait(false);
            await DiscoveryDeniedAsync(kind, "TEST_ALREADY_OPEN", tenantId, connectionId, revision.RevisionId, HostOf(revision), cancellationToken).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Connectors: {Kind} test {TestId} requested for connection {ConnectionId} by {UserId} in tenant {TenantId}.", kind, test.TestId, connectionId, userId, tenantId);
        return test;
    }

    /// <summary>Picks the revision a test targets exactly as the store does: the one named (it must be Draft or Active), else the Active one, else the Draft.</summary>
    /// <param name="detail">The connection with its revisions.</param>
    /// <param name="named">The revision the caller named, or null.</param>
    /// <returns>The revision to test.</returns>
    /// <remarks>Steps: a named revision of another connection or one that does not exist is a not-found; one that is neither Draft nor Active is 400 REVISION_NOT_TESTABLE; with none named the Active revision wins over the Draft; with neither it is a not-found.</remarks>
    private static ConnectionRevisionRecord ResolveRevision(ConnectionDetail detail, Guid? named)
    {
        if (named is { } id)
        {
            var found = detail.Revisions.FirstOrDefault(r => r.RevisionId == id) ?? throw new AgentCatalogNotFoundException();
            return found.Status is "Draft" or "Active" ? found : throw new AgentCatalogValidationException("REVISION_NOT_TESTABLE", "Only a Draft or Active revision can be tested.");
        }

        return detail.Revisions.FirstOrDefault(r => r.Status == "Active") ?? detail.Revisions.FirstOrDefault(r => r.Status == "Draft") ?? throw new AgentCatalogNotFoundException();
    }

    /// <summary>The host and port of a revision's base URL as audit text, or null when it is not a URL.</summary>
    /// <param name="revision">The revision.</param>
    /// <returns>The normalised host and port, or null.</returns>
    private static string? HostOf(ConnectionRevisionRecord revision) =>
        Uri.TryCreate(revision.BaseUrl, UriKind.Absolute, out var baseUri) ? CredentialHostNormalizer.FromUrl(baseUri).Value?.Display : null;

    /// <summary>Writes connectors.discovery.requested Denied for a refused sample request (WA-F06): host only, never the path, query or URL.</summary>
    /// <param name="kind">The test kind; nothing is written unless it is SampleRequest.</param>
    /// <param name="code">The refusal code.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revisionId">The revision, when known.</param>
    /// <param name="host">The host and port, when known.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the best-effort record was attempted.</returns>
    private async Task DiscoveryDeniedAsync(string? kind, string code, Guid tenantId, Guid connectionId, Guid? revisionId, string? host, CancellationToken cancellationToken)
    {
        if (kind != "SampleRequest" || _discoveryAudit is null)
        {
            return;
        }

        try
        {
            await _discoveryAudit.RecordAsync(
                new WizardAuditEvent(WizardAuditAction.DiscoveryRequested, WizardAuditOutcome.Denied, code, tenantId, connectionId, revisionId, Kind: "SampleRequest", Host: host), required: false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Connectors: a discovery audit record could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }

    /// <summary>Writes the test-request audit record; a null audit seam refuses a REQUIRED write (a test request is never accepted unaudited) and ignores a best-effort one.</summary>
    /// <param name="auditEvent">The facts.</param>
    /// <param name="required">True: a failed write throws.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is written.</returns>
    private async Task AuditTestAsync(ConnectorTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken)
    {
        if (_testAudit is null)
        {
            if (required)
            {
                throw new InvalidOperationException("No audit writer is composed for connection tests.");
            }

            return;
        }

        try
        {
            await _testAudit.RecordAsync(auditEvent, required, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("Connectors: a test request audit record could not be written ({FailureType}); the refusal stands.", ex.GetType().Name);
        }
    }

    /// <summary>The revision state and the credential mode the Runner is expected to use, for the audit record only (the Runner decides for real, and the Broker again).</summary>
    private async Task<(string? RevisionState, string? Expected)> AdvisoryCredentialModeAsync(Guid tenantId, ConnectionRevisionRecord revision, string kind, string? path, CancellationToken cancellationToken)
    {
        if (string.Equals(kind, "BrowserOpen", StringComparison.Ordinal))
        {
            // The start page is opened with no credential at all.
            return (revision.Status, "NotNeeded");
        }

        if (revision.CredentialTargetType is null || revision.CredentialScopeName is null)
        {
            return (revision.Status, "NoScope");
        }

        if (_hostPolicy is null || !Uri.TryCreate(revision.BaseUrl.TrimEnd('/') + (path ?? string.Empty), UriKind.Absolute, out var target)
            || CredentialHostNormalizer.FromUrl(target).Value is not { } host)
        {
            return (revision.Status, "Unknown");
        }

        var state = string.Equals(revision.Status, "Active", StringComparison.Ordinal) ? CredentialRevisionState.Active : CredentialRevisionState.Draft;
        // WA-F10: every known kind is mapped explicitly and an unknown kind is refused (Unknown mode), never silently treated as a reachability test.
        CredentialHostPurpose? purpose = kind switch
        {
            "Reachability" => CredentialHostPurpose.ConnectionTest,
            "SampleRequest" => CredentialHostPurpose.SampleRequest,
            "TestRequest" => CredentialHostPurpose.TestRequest,
            _ => null,
        };
        if (purpose is null)
        {
            return (revision.Status, "Unknown");
        }

        var decision = await _hostPolicy.EvaluateAsync(
            new CredentialHostQuery(tenantId, revision.CredentialTargetType, revision.CredentialScopeName, host, state, purpose.Value, revision.RevisionId), cancellationToken).ConfigureAwait(false);
        return (revision.Status, decision.MayDeliver ? "Used" : "HostNotAllowed");
    }

    /// <summary>The name of the query parameter the manifest's credential occupies (apiKey in query placement), or null.</summary>
    private static string? CredentialParameterName(string manifestJson)
    {
        try
        {
            using var document = JsonDocument.Parse(manifestJson);
            return document.RootElement.TryGetProperty("auth", out var auth)
                && auth.TryGetProperty("placement", out var placement)
                && placement.TryGetProperty("in", out var place) && place.GetString() == "query"
                && placement.TryGetProperty("name", out var name)
                    ? name.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<ConnectionTestRecord> GetTestAsync(Guid connectionId, Guid testId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var test = await _store.FindTestAsync(tenantId, connectionId, testId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (test.CredentialMode is not ("HostNotAllowed" or "NoAllowedHosts"))
        {
            return test;
        }

        // The plain message: the credential was NOT used because it goes only to the destination of an approved connection.
        var revision = await _store.FindRevisionAsync(tenantId, test.RevisionId, cancellationToken).ConfigureAwait(false);
        var message = "Credential " + (revision?.CredentialScopeName ?? "this scope") + " was not sent: it goes only to the destination of an approved connection (submit this connection for approval first, and keep its destination unchanged while another approved connection uses the credential)."
            ;
        return test with { CredentialMessage = message };
    }

    /// <summary>Validates and normalises revision content; throws a coded validation exception with masked paths.</summary>
    private async Task<ConnectionRevisionContent> ValidateContentAsync(Guid tenantId, string manifestJson, ConnectionRevisionContent content, CancellationToken cancellationToken)
    {
        var scopeAllowed = content.CredentialScopeName is null || content.CredentialTargetType is null
            || await _store.IsScopeAllowedAsync(tenantId, content.CredentialTargetType, content.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var details = _checker.Check(manifestJson, content, scopeAllowed);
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
