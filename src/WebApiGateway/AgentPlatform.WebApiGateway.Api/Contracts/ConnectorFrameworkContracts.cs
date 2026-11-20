// File: ConnectorFrameworkContracts.cs
// Request bodies of the connector authoring routes (build-connector-framework part 1): api/v1/connector-definitions and
// api/v1/connections. Responses are the Application records (DefinitionSummary, DefinitionDetail, DefinitionVersionRecord, ConnectionSummary,
// ConnectionDetail, ConnectionRevisionRecord, ConnectionTestRecord, ConnectorImportResult) serialised as they are. No request type has a tenant
// or user field, and none carries authoredBy, publishedBy, activatedBy or requestedBy: identity comes only from the validated token (C1);
// an extra property in a body is ignored by the JSON binder. A manifest or parameters object is accepted as a JSON object (or as text).

using System.Text.Json;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Create a connector definition. The manifest is optional; without it a starter manifest with one example operation is created.</summary>
/// <param name="Key">Tenant-unique key, ^[a-z][a-z0-9_.-]{1,63}$.</param>
/// <param name="Engine">Engine type (HttpApi today).</param>
/// <param name="Provider">Provider (generic today).</param>
/// <param name="DisplayName">Display name, 1 to 200 characters.</param>
/// <param name="Description">Description, plain text, up to 2,000 characters.</param>
/// <param name="IconKey">An icon key from the fixed list (http, api, database, file, cloud, mail, chat, calendar, code, generic).</param>
/// <param name="Manifest">The manifest as a JSON object or JSON text.</param>
public sealed record CreateConnectorDefinitionHttpRequest(
    string? Key, string? Engine, string? Provider, string? DisplayName, string? Description, string? IconKey, JsonElement? Manifest);

/// <summary>Save a definition's draft.</summary>
/// <param name="Manifest">The manifest as a JSON object or JSON text.</param>
public sealed record SaveConnectorDraftHttpRequest(JsonElement? Manifest);

/// <summary>An import: the file text (or, for a manifest import, the manifest object) and where it lands.</summary>
/// <param name="Content">The file text (OpenAPI JSON or YAML, Postman JSON, manifest JSON). At most 2 MiB.</param>
/// <param name="Manifest">For a manifest import only: the manifest as a JSON object instead of Content.</param>
/// <param name="DefinitionId">An existing definition to add a draft to; omit to create a new definition.</param>
/// <param name="Key">The key of a new definition (required when DefinitionId is omitted).</param>
/// <param name="DisplayName">Display name of a new definition (defaults to the file's title).</param>
/// <param name="Description">Description of a new definition.</param>
/// <param name="IconKey">Icon key of a new definition.</param>
public sealed record ConnectorImportHttpRequest(
    string? Content, JsonElement? Manifest, Guid? DefinitionId, string? Key, string? DisplayName, string? Description, string? IconKey);

/// <summary>A preview-only file import (build-connection-wizard): the format and the file text; nothing is stored.</summary>
/// <param name="Format">openapi, postman or manifest.</param>
/// <param name="Content">The file text (at most 2 MiB).</param>
/// <param name="Manifest">For a manifest preview only: the manifest as a JSON object instead of Content.</param>
public sealed record ConnectorImportPreviewHttpRequest(string? Format, string? Content, JsonElement? Manifest);

/// <summary>Create a connection with its first Draft revision.</summary>
/// <param name="DefinitionId">The definition to bind.</param>
/// <param name="Name">Tenant-unique name.</param>
/// <param name="Description">Description.</param>
/// <param name="BaseUrl">Base URL (https, no userinfo, query or fragment, an allowed port and host).</param>
/// <param name="Parameters">Parameters object validated against the definition's connection-parameters schema.</param>
/// <param name="CredentialTargetType">Credential target type (HttpApi), or omit.</param>
/// <param name="CredentialScopeName">Credential scope name from the platform's allowed list, or omit.</param>
/// <param name="MaxRecordsPerCall">Record cap, 1 to 1,000 (default 1,000).</param>
public sealed record CreateConnectionHttpRequest(
    Guid? DefinitionId, string? Name, string? Description, string? BaseUrl, JsonElement? Parameters, string? CredentialTargetType, string? CredentialScopeName, int? MaxRecordsPerCall);

/// <summary>Rename a connection. Only the name and description: a security field is never accepted here (C18).</summary>
/// <param name="Name">New name.</param>
/// <param name="Description">New description.</param>
public sealed record UpdateConnectionHttpRequest(string? Name, string? Description);

/// <summary>Save a Draft revision of a connection.</summary>
/// <param name="BaseUrl">Base URL.</param>
/// <param name="Parameters">Parameters object.</param>
/// <param name="CredentialTargetType">Credential target type, or omit.</param>
/// <param name="CredentialScopeName">Credential scope name, or omit.</param>
/// <param name="MaxRecordsPerCall">Record cap, 1 to 1,000.</param>
public sealed record SaveConnectionRevisionHttpRequest(
    string? BaseUrl, JsonElement? Parameters, string? CredentialTargetType, string? CredentialScopeName, int? MaxRecordsPerCall);

/// <summary>Request a connection test. Ids, a kind and a read-only request path: the revision to test (Draft or Active; omit for the Active one) and, for a test request, GET or HEAD of a path under the base URL.</summary>
/// <param name="RevisionId">The revision to test.</param>
/// <param name="Kind">reachability (the default: the base URL itself), testRequest (base URL plus <paramref name="Path"/>) or sampleRequest (a pasted <paramref name="Url"/> under the base URL; the Runner proposes an operation).</param>
/// <param name="Method">GET (the default) or HEAD; anything else is refused (TEST_METHOD_NOT_ALLOWED).</param>
/// <param name="Path">For testRequest: the path (and optional query) under the base URL. Never a secret: a secret-like query name or value is refused (TEST_PATH_INVALID).</param>
/// <param name="Url">For sampleRequest: the pasted URL, which must be under the Draft revision's base URL (SAMPLE_URL_NOT_UNDER_BASE_URL); a secret in it is refused (TEST_PATH_INVALID).</param>
public sealed record RequestConnectionTestHttpRequest(Guid? RevisionId, string? Kind = null, string? Method = null, string? Path = null, string? Url = null);

/// <summary>Add an allowed host to a credential scope. The tenant and the requester come from the token, never this body.</summary>
/// <param name="Host">The host text: a name, an IP literal, <c>host:port</c> or (HttpApi and Browser only) <c>*.suffix</c>.</param>
/// <param name="Port">An explicit port, or null for the target type's default (443; 1433 for a database).</param>
public sealed record AddAllowedHostHttpRequest(string? Host, int? Port);

/// <summary>One allowed-host entry (Pending until a different person approves it).</summary>
/// <param name="EntryId">The entry id.</param>
/// <param name="Host">The normalised host or <c>*.suffix</c> pattern.</param>
/// <param name="Port">The explicit port.</param>
/// <param name="IsWildcard">True for a wildcard entry (the Console shows a warning for it).</param>
/// <param name="Status">Pending or Active.</param>
/// <param name="AddedBy">The user who added it.</param>
/// <param name="AddedAt">When it was added (UTC).</param>
/// <param name="ApprovedBy">The approver, once Active.</param>
/// <param name="ApprovedAt">When it was approved (UTC).</param>
/// <param name="RowVersion">The token an approve or remove sends as If-Match.</param>
public sealed record AllowedHostEntryDto(
    Guid EntryId, string Host, int Port, bool IsWildcard, string Status, Guid AddedBy, DateTime AddedAt, Guid? ApprovedBy, DateTime? ApprovedAt, string RowVersion);

/// <summary>One catalog credential scope with this tenant's allowed-hosts state (what the credential picker and the Admin screen read).</summary>
/// <param name="TargetType">The target type.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="IsBound">True once a host was approved: only listed hosts receive the credential. False is the "no allowed hosts set" state.</param>
/// <param name="Warning">The warning text for a scope with no allowed hosts set; null when bound.</param>
/// <param name="ActiveConnectionCount">Active connection revisions of this tenant that use the scope.</param>
/// <param name="AllowedHosts">The Pending and Active entries.</param>
public sealed record CredentialScopeDto(string TargetType, string ScopeName, bool IsBound, string? Warning, int ActiveConnectionCount, IReadOnlyList<AllowedHostEntryDto> AllowedHosts);
