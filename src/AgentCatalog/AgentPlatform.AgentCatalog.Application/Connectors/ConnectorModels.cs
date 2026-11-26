// File: ConnectorModels.cs
// The records of the connector authoring API (build-connector-framework, part 1): definitions and their versions, connections and
// their revisions, connection tests and the import result. They are also the JSON bodies of the Gateway routes api/v1/connector-definitions
// and api/v1/connections, so no secret can appear in them: a definition holds a manifest (no secrets by C9), a connection revision holds a
// base URL, parameters and a credential target and scope NAME only. RowVersion is the 16-hex-character concurrency token sent back
// as If-Match on publish and activate.

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>A definition in a list.</summary>
/// <param name="DefinitionId">Definition id.</param>
/// <param name="Key">Tenant-unique key.</param>
/// <param name="Engine">Engine type (HttpApi).</param>
/// <param name="Provider">Provider (generic).</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Description">Description (plain text).</param>
/// <param name="IconKey">Icon key from the fixed list.</param>
/// <param name="CreatedAt">Creation time (UTC).</param>
/// <param name="IsArchived">True after the kill switch.</param>
/// <param name="LatestVersionNumber">Highest version number.</param>
/// <param name="DraftVersionId">The one draft, if any.</param>
/// <param name="LatestPublishedVersionId">The newest Published version, if any.</param>
/// <param name="LatestPublishedVersionNumber">Its number.</param>
/// <param name="OwnerConnectionId">build-connection-wizard: the one connection a wizard-generated definition belongs to; null for a legacy (possibly shared) definition.</param>
public sealed record DefinitionSummary(
    Guid DefinitionId, string Key, string Engine, string Provider, string DisplayName, string Description, string IconKey,
    DateTime CreatedAt, bool IsArchived, int? LatestVersionNumber, Guid? DraftVersionId, Guid? LatestPublishedVersionId, int? LatestPublishedVersionNumber,
    Guid? OwnerConnectionId = null);

/// <summary>A version row without its manifest.</summary>
/// <param name="DefinitionVersionId">Version id.</param>
/// <param name="VersionNumber">Number within the definition.</param>
/// <param name="Status">Draft, Published, Deprecated or Archived.</param>
/// <param name="AuthoredBy">The last user to save the content.</param>
/// <param name="AuthoredAt">When.</param>
/// <param name="PublishedBy">The publisher.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="RowVersion">Concurrency token (If-Match).</param>
public sealed record DefinitionVersionSummary(
    Guid DefinitionVersionId, int VersionNumber, string Status, Guid AuthoredBy, DateTime AuthoredAt, Guid? PublishedBy, DateTime? PublishedAt, string RowVersion);

/// <summary>A definition with its versions.</summary>
/// <param name="Definition">The definition.</param>
/// <param name="Versions">Versions, newest first.</param>
public sealed record DefinitionDetail(DefinitionSummary Definition, IReadOnlyList<DefinitionVersionSummary> Versions);

/// <summary>One version with its manifest.</summary>
/// <param name="DefinitionVersionId">Version id.</param>
/// <param name="DefinitionId">Definition id.</param>
/// <param name="Key">Definition key.</param>
/// <param name="Engine">Engine type.</param>
/// <param name="Provider">Provider.</param>
/// <param name="VersionNumber">Number.</param>
/// <param name="Status">Status.</param>
/// <param name="ManifestJson">The manifest text.</param>
/// <param name="ManifestSha256">Hex hash, set at publish.</param>
/// <param name="AuthoredBy">The last author.</param>
/// <param name="AuthoredAt">When.</param>
/// <param name="PublishedBy">The publisher.</param>
/// <param name="PublishedAt">When.</param>
/// <param name="StatusChangedBy">Who last moved the status (deprecate, archive).</param>
/// <param name="StatusChangedAt">When.</param>
/// <param name="RowVersion">Concurrency token.</param>
/// <param name="DefinitionArchived">True when the definition was archived.</param>
/// <param name="OwnerConnectionId">build-connection-wizard: the connection that owns the definition (its publish goes through that connection's approval), or null for a legacy definition.</param>
public sealed record DefinitionVersionRecord(
    Guid DefinitionVersionId, Guid DefinitionId, string Key, string Engine, string Provider, int VersionNumber, string Status, string ManifestJson,
    string? ManifestSha256, Guid AuthoredBy, DateTime AuthoredAt, Guid? PublishedBy, DateTime? PublishedAt, Guid? StatusChangedBy, DateTime? StatusChangedAt,
    string RowVersion, bool DefinitionArchived, Guid? OwnerConnectionId = null);

/// <summary>The identity fields of a new definition (the manifest is stored on its first Draft).</summary>
/// <param name="Key">Tenant-unique key, ^[a-z][a-z0-9_.-]{1,63}$.</param>
/// <param name="Engine">Engine type.</param>
/// <param name="Provider">Provider.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Description">Description.</param>
/// <param name="IconKey">Icon key.</param>
public sealed record NewDefinition(string Key, string Engine, string Provider, string DisplayName, string Description, string IconKey);

/// <summary>What a create or import returns.</summary>
/// <param name="DefinitionId">The definition.</param>
/// <param name="DefinitionVersionId">The draft version.</param>
public sealed record DefinitionCreated(Guid DefinitionId, Guid DefinitionVersionId);

/// <summary>A connection in a list.</summary>
/// <param name="ConnectionId">Connection id.</param>
/// <param name="DefinitionId">The definition it binds.</param>
/// <param name="DefinitionKey">That definition's key.</param>
/// <param name="Name">Tenant-unique name.</param>
/// <param name="Description">Description.</param>
/// <param name="ActiveRevisionId">The revision tools use, or null.</param>
/// <param name="CreatedAt">Creation time (UTC).</param>
/// <param name="IsArchived">True after the kill switch.</param>
/// <param name="RowVersion">Concurrency token of the connection row.</param>
/// <param name="DefinitionOwned">build-connection-wizard: true when the definition was generated by the wizard for this connection (approved as one unit; the Advanced tab shows it).</param>
/// <param name="TypeKey">The connection type key shown in the list (rest-api, sql-server, or the engine name in lower case), derived from the definition's engine and provider; null when not computed.</param>
/// <param name="Target">Where the connection points, for display only: the base URL's host (with the port when it is not the scheme default) for REST, or server[:port]/database for a relational connection; never a path, query, user name or secret. Null when unknown.</param>
/// <param name="ToolCount">How many non-archived tools have a version pinned to this connection. This is a TENANT-WIDE count: the tool catalogue is tenant scoped (a project filter is optional there), so no per-caller project filtering applies.</param>
/// <param name="CredentialTargetType">build-browser-connection-wizard A6 (additive): the credential target type of the Active revision, else the Draft; null when none or no credential. A pointer only, never a secret.</param>
/// <param name="CredentialScopeName">build-browser-connection-wizard A6 (additive): the credential scope name of the Active revision, else the Draft; null when none. A pointer only, never a secret.</param>
public sealed record ConnectionSummary(
    Guid ConnectionId, Guid DefinitionId, string DefinitionKey, string Name, string Description, Guid? ActiveRevisionId, DateTime CreatedAt, bool IsArchived, string RowVersion,
    bool DefinitionOwned = false, string? TypeKey = null, string? Target = null, int ToolCount = 0, string? CredentialTargetType = null, string? CredentialScopeName = null);

/// <summary>One connection revision: the security-relevant fields, immutable once Active.</summary>
/// <param name="RevisionId">Revision id.</param>
/// <param name="ConnectionId">Connection id.</param>
/// <param name="RevisionNumber">Number within the connection.</param>
/// <param name="Status">Draft, Active, Superseded or Discarded.</param>
/// <param name="BaseUrl">Base URL (C21).</param>
/// <param name="ParametersJson">Parameters object, validated against the definition's schema.</param>
/// <param name="CredentialTargetType">Credential target type, or null.</param>
/// <param name="CredentialScopeName">Credential scope name, or null.</param>
/// <param name="MaxRecordsPerCall">Record cap 1 to 1,000.</param>
/// <param name="AuthoredBy">The last author of the draft.</param>
/// <param name="AuthoredAt">When.</param>
/// <param name="ActivatedBy">The activator.</param>
/// <param name="ActivatedAt">When.</param>
/// <param name="RowVersion">Concurrency token (If-Match on activate).</param>
/// <param name="LoginReplacedAt">SE-L01 (additive, read-only, set by GET /connections/{id} only): when the stored login behind this revision's credential pair was last replaced after its first write; null when never replaced or the pair is not a login registered from the Console.</param>
/// <param name="LoginReplacedByName">SE-L01: the display name (never an e-mail address) of the person who replaced it; null with <paramref name="LoginReplacedAt"/>.</param>
public sealed record ConnectionRevisionRecord(
    Guid RevisionId, Guid ConnectionId, int RevisionNumber, string Status, string BaseUrl, string ParametersJson, string? CredentialTargetType,
    string? CredentialScopeName, int MaxRecordsPerCall, Guid AuthoredBy, DateTime AuthoredAt, Guid? ActivatedBy, DateTime? ActivatedAt, string RowVersion,
    DateTime? LoginReplacedAt = null, string? LoginReplacedByName = null);

/// <summary>A connection with its revisions.</summary>
/// <param name="Connection">The connection.</param>
/// <param name="Revisions">Revisions, newest first.</param>
public sealed record ConnectionDetail(ConnectionSummary Connection, IReadOnlyList<ConnectionRevisionRecord> Revisions);

/// <summary>The content of a connection revision as submitted.</summary>
/// <param name="BaseUrl">Base URL.</param>
/// <param name="ParametersJson">Parameters object text; empty means {}.</param>
/// <param name="CredentialTargetType">Credential target type, or null.</param>
/// <param name="CredentialScopeName">Credential scope name, or null.</param>
/// <param name="MaxRecordsPerCall">Record cap; null means 1,000.</param>
public sealed record ConnectionRevisionContent(string BaseUrl, string? ParametersJson, string? CredentialTargetType, string? CredentialScopeName, int? MaxRecordsPerCall);

/// <summary>What creating a connection returns.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">Its first draft revision.</param>
public sealed record ConnectionCreated(Guid ConnectionId, Guid RevisionId);

/// <summary>A test-connection request or result. Ids, status and a generic result code only (C28).</summary>
/// <param name="TestId">Test id.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision tested (Draft or Active).</param>
/// <param name="Status">Pending, Running, Completed or Expired.</param>
/// <param name="RequestedAt">When requested.</param>
/// <param name="CompletedAt">When completed.</param>
/// <param name="ResultCode">OK, HOST_NOT_ALLOWED, PRIVATE_ADDRESS, DNS_FAILED, CONNECT_FAILED, TLS_FAILED, TIMEOUT, HTTP_STATUS or REDIRECT_NOT_FOLLOWED.</param>
/// <param name="HttpStatus">Status code seen, if any.</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
/// <param name="Kind">Reachability, TestRequest, SampleRequest (build-connection-wizard) or BrowserOpen (build-browser-connection-wizard: the Runner opened the start page once).</param>
/// <param name="CredentialMode">What the Runner did about the credential: NotNeeded, Used, NoScope, HostNotAllowed, NoAllowedHosts (retired, kept for old rows) or CredentialFailed; null until completed. HostNotAllowed now means the credential was not sent because it goes only to the destination of an approved connection.</param>
/// <param name="PreviewJson">The bounded type-skeleton preview of the response (never a value), or null.</param>
/// <param name="ProposalJson">For a SampleRequest: the proposal of an operation (method, path template, parameter names and types, response schema; never a value), or null. Written by the Runner.</param>
/// <param name="SameOrigin">BrowserOpen only: true when the final page's origin equals the start URL's origin (the Console warns when false, because a login is typed only on the start origin); null for other kinds and until completed. Derived from the stored PreviewJson ({"sameOrigin":true|false}); no page text, title, path or query is ever stored.</param>
/// <param name="CredentialMessage">The plain-language sentence for a test that ran WITHOUT its credential because the host is not allowed ("This host is not allowed for credential &lt;scope&gt;; ask an Admin to allow it."), or null. Set when a test is read.</param>
public sealed record ConnectionTestRecord(
    Guid TestId, Guid ConnectionId, Guid RevisionId, string Status, DateTime RequestedAt, DateTime? CompletedAt, string? ResultCode, int? HttpStatus, int? ElapsedMs,
    string Kind = "Reachability", string? CredentialMode = null, string? PreviewJson = null, string? CredentialMessage = null, string? ProposalJson = null, bool? SameOrigin = null);

/// <summary>What a test request asks for (build-connection-wizard, section 5.3). Nothing else of the body is stored.</summary>
/// <param name="RevisionId">The revision to test (Draft or Active), or null for the connection's Active revision, else its Draft.</param>
/// <param name="Kind">reachability (the base URL itself) or testRequest (base URL plus <paramref name="Path"/>); sampleRequest arrives with the wizard's discovery step.</param>
/// <param name="Method">GET (the default) or HEAD.</param>
/// <param name="Path">For testRequest: the path (and optional query) under the base URL.</param>
/// <param name="Url">For sampleRequest: the pasted URL, which must be under the revision's base URL (it is split into a path before anything is stored).</param>
public sealed record ConnectionTestRequest(Guid? RevisionId, string Kind = "reachability", string? Method = null, string? Path = null, string? Url = null);

/// <summary>What the store inserts for a test (already validated by the service).</summary>
/// <param name="Kind">Reachability, TestRequest or SampleRequest.</param>
/// <param name="Method">GET or HEAD, or null for Reachability.</param>
/// <param name="Path">The validated path and query for TestRequest and SampleRequest, else null.</param>
/// <param name="TestId">The id the service already audited the request under (WA-F09: the required record is written before the row exists), or null to let the store generate one.</param>
public sealed record ConnectionTestSpec(string Kind, string? Method, string? Path, Guid? TestId = null)
{
    /// <summary>The plain reachability test of before (no method, no path).</summary>
    public static ConnectionTestSpec Reachability { get; } = new("Reachability", null, null);
}

/// <summary>A hint shown to the user after an import; never part of an operation.</summary>
/// <param name="BaseUrl">The server URL the file named (first one), or null.</param>
/// <param name="AuthType">The auth scheme type the file used (none, apiKey, bearer, basic, oauth2ClientCredentials), or null. Values are always dropped.</param>
public sealed record ConnectionHint(string? BaseUrl, string? AuthType);

/// <summary>An operation the import did not keep.</summary>
/// <param name="Name">A short label such as the method and path.</param>
/// <param name="Reason">Fixed reason text.</param>
public sealed record ImportSkipped(string Name, string Reason);

/// <summary>The result of an OpenAPI, Postman or manifest import.</summary>
/// <param name="DefinitionId">The definition holding the new draft.</param>
/// <param name="DefinitionVersionId">The draft version.</param>
/// <param name="RowVersion">The draft's concurrency token.</param>
/// <param name="Hint">Connection hint (server and auth type).</param>
/// <param name="Skipped">Operations dropped (not GET or HEAD, unresolvable).</param>
/// <param name="Warnings">Other notes (dropped scripts, unsupported features).</param>
public sealed record ConnectorImportResult(
    Guid DefinitionId, Guid DefinitionVersionId, string RowVersion, ConnectionHint Hint, IReadOnlyList<ImportSkipped> Skipped, IReadOnlyList<string> Warnings);

/// <summary>The proposal of a preview-only import: what the file would become, with nothing stored.</summary>
/// <param name="ManifestJson">The proposed manifest (validated).</param>
/// <param name="Hint">Connection hint (server and auth type).</param>
/// <param name="Skipped">Operations dropped (not GET or HEAD, unresolvable).</param>
/// <param name="Warnings">Other notes (dropped scripts, unsupported features).</param>
public sealed record ConnectorImportPreview(string ManifestJson, ConnectionHint Hint, IReadOnlyList<ImportSkipped> Skipped, IReadOnlyList<string> Warnings);

/// <summary>Where an import lands: an existing definition, or a new one described here.</summary>
/// <param name="DefinitionId">An existing definition to add a draft to; null to create one.</param>
/// <param name="Key">Key of a new definition.</param>
/// <param name="DisplayName">Display name of a new definition (defaults to the imported title).</param>
/// <param name="Description">Description of a new definition.</param>
/// <param name="IconKey">Icon key of a new definition.</param>
public sealed record ImportTarget(Guid? DefinitionId, string? Key, string? DisplayName, string? Description, string? IconKey);
