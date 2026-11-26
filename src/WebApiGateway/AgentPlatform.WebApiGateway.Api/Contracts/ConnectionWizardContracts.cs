// File: ConnectionWizardContracts.cs
// The HTTP request bodies of the connection wizard's authoring routes (build-connection-wizard part A2): the one-transaction save, the approval's echoed hashes, import by URL and its
// accept, and draft tool generation. Every field is optional on the wire so the service, not the model binder, produces the coded 400 for a missing one. Tenant, user and requester
// are NEVER body fields (C1); a body carries ids of the caller's own objects, plain text and numbers, never a secret (a credential is chosen by scope NAME).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One parameter of a wizard operation.</summary>
/// <param name="Name">The parameter name.</param>
/// <param name="In">path or query.</param>
/// <param name="Type">string, integer, number or boolean.</param>
/// <param name="Required">Whether it must be supplied.</param>
public sealed record WizardParameterHttpRequest(string? Name, string? In, string? Type, bool? Required);

/// <summary>One operation the user ticked in Discover.</summary>
/// <param name="Key">Operation key, ^[a-z][a-z0-9_]{1,63}$.</param>
/// <param name="DisplayName">Display name.</param>
/// <param name="Category">Category label, or null.</param>
/// <param name="Description">What it does.</param>
/// <param name="Method">GET or HEAD.</param>
/// <param name="Path">Path template such as /vendors/{id}.</param>
/// <param name="RecordsPath">Where the records are in the response, or empty.</param>
/// <param name="Parameters">Declared parameters.</param>
public sealed record WizardOperationHttpRequest(
    string? Key, string? DisplayName, string? Category, string? Description, string? Method, string? Path, string? RecordsPath, List<WizardParameterHttpRequest>? Parameters);

/// <summary>Save the wizard's connection (create when it is posted to the collection, update when it is put to a connection).</summary>
/// <param name="TypeKey">The type key from GET api/v1/connection-types (rest-api).</param>
/// <param name="Name">Connection name, unique in the tenant.</param>
/// <param name="Description">Description.</param>
/// <param name="BaseUrl">Base URL.</param>
/// <param name="CredentialTargetType">HttpApi (defaulted when a scope is given).</param>
/// <param name="CredentialScopeName">The picked credential scope NAME, or null.</param>
/// <param name="MaxRecordsPerCall">Record cap, or null.</param>
/// <param name="Parameters">Connection parameters (object or JSON text), or null.</param>
/// <param name="Auth">The manifest auth block (type, placement), or null for none.</param>
/// <param name="Operations">The operations ticked in Discover; may be empty on the first save.</param>
/// <param name="Manifest">An explicit manifest (object or text) used instead of the generated one, or null.</param>
/// <param name="Relational">SQL Server: the connection details (server, port, database, encryptMode, trustServerCertificate, readIntent, costGuardMode, costGuardLimit); BaseUrl, Parameters and MaxRecordsPerCall do not apply.</param>
/// <param name="Discovery">SQL Server: the finished Discover job and the operation keys the user ticked.</param>
/// <param name="Mailbox">Mailbox (type mailbox): the details { protocol: imap | graph, server, port, security: implicitTls | startTls, mailboxAddress }; BaseUrl, Parameters and MaxRecordsPerCall do not apply. No secret member exists.</param>
/// <param name="Browser">Browser (type browser): the details { startUrl, sessionMode: perRun | perNode, screenshotOnFailure, screenshotPerStep, trace, acceptDownloads }; BaseUrl, Parameters and MaxRecordsPerCall do not apply. No secret member exists.</param>
public sealed record SaveWizardConnectionHttpRequest(
    string? TypeKey, string? Name, string? Description, string? BaseUrl, string? CredentialTargetType, string? CredentialScopeName, int? MaxRecordsPerCall,
    JsonElement? Parameters, JsonElement? Auth, List<WizardOperationHttpRequest>? Operations, JsonElement? Manifest,
    RelationalDetailsInput? Relational = null, RelationalDiscoveryHttpRequest? Discovery = null, MailboxDetailsInput? Mailbox = null, BrowserDetailsInput? Browser = null);

/// <summary>The Discover choice of a SQL Server save.</summary>
/// <param name="JobId">The Completed Discover job of this connection.</param>
/// <param name="Keys">The item keys (operation keys) the user ticked; at least one.</param>
public sealed record RelationalDiscoveryHttpRequest(Guid? JobId, List<string>? Keys);

/// <summary>Request a relational Test or Discover job.</summary>
/// <param name="Kind">test or discover.</param>
public sealed record RelationalJobHttpRequest(string? Kind);

/// <summary>What the approver sends back: the two hashes of what the review panel showed.</summary>
/// <param name="ManifestSha256">The manifest hash from the submission view.</param>
/// <param name="RevisionSha256">The revision hash from the submission view.</param>
public sealed record ApproveSubmissionHttpRequest(string? ManifestSha256, string? RevisionSha256);

/// <summary>Fetch a spec by URL in the Runner.</summary>
/// <param name="Format">openapi or postman.</param>
/// <param name="Url">An https link; a signed or credentialed link is refused (IMPORT_URL_SIGNED).</param>
/// <param name="ConnectionId">The connection the import is for, or null.</param>
public sealed record ImportByUrlHttpRequest(string? Format, string? Url, Guid? ConnectionId);

/// <summary>Where an accepted import lands.</summary>
/// <param name="DefinitionId">An existing definition to add a draft to; null to create one.</param>
/// <param name="Key">Key of a new definition.</param>
/// <param name="DisplayName">Display name of a new definition.</param>
/// <param name="Description">Description of a new definition.</param>
/// <param name="IconKey">Icon key of a new definition.</param>
public sealed record AcceptImportHttpRequest(Guid? DefinitionId, string? Key, string? DisplayName, string? Description, string? IconKey);

/// <summary>Generate draft tools from a connection's operations.</summary>
/// <param name="ProjectId">The project the tools belong to, or null for tenant-wide tools.</param>
/// <param name="OperationKeys">Operation keys; null or empty means all.</param>
public sealed record GenerateDraftToolsHttpRequest(Guid? ProjectId, List<string>? OperationKeys);
