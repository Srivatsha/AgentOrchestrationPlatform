// File: ConnectorDefinitionsController.cs
// HTTP entry point for tenant-defined connector definitions (build-connector-framework, D1, D2, D12). No business logic here: every action
// calls IConnectorDefinitionService, and CatalogControllerBase turns its exceptions into status codes (404 for a missing or foreign id, the
// same body; 400 with the problem members code and errors for a manifest that fails validation; 403 with code MAKER_CHECKER when the author
// publishes; 409 for a stale If-Match; 428 for no If-Match). Permissions: reads agents.view; create, draft, import, deprecate, archive
// connectors.manage; publish connectors.publish with an If-Match header carrying the version's ETag. Tenant and user come only from the
// validated token. This is a different surface from api/v1/connectors, which stays the read-only built-in catalog.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Connector definitions and their versions: list, read, create, draft, import, export, publish, deprecate, archive.</summary>
[ApiController]
[Route("api/v1/connector-definitions")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectorDefinitionsController : CatalogControllerBase
{
    private readonly IConnectorDefinitionService _service;
    private readonly ISpecImportService _imports;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The definition service.</param>
    /// <param name="imports">Import by URL (job rows for the Runner; this host never fetches).</param>
    public ConnectorDefinitionsController(IConnectorDefinitionService service, ISpecImportService imports)
    {
        _service = service;
        _imports = imports;
    }

    /// <summary>Lists the tenant's definitions; <c>includeArchived=true</c> also needs connectors.manage.</summary>
    /// <param name="includeArchived">True to include archived definitions.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] bool includeArchived, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ListAsync(includeArchived, cancellationToken).ConfigureAwait(false)));

    /// <summary>Creates a definition and its first draft (a starter manifest when none is sent). 201 with definitionId and definitionVersionId.</summary>
    /// <param name="request">The identity fields and the optional manifest.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionCreated)]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Create([FromBody] CreateConnectorDefinitionHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var created = await _service.CreateAsync(
            new NewDefinition(request.Key ?? string.Empty, request.Engine ?? string.Empty, request.Provider ?? string.Empty, request.DisplayName ?? string.Empty, request.Description ?? string.Empty, request.IconKey ?? "generic"),
            ManifestText(request.Manifest), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/connector-definitions/{created.DefinitionId}", created);
    });

    /// <summary>Reads one definition with its versions. 404 for a missing or other-tenant id.</summary>
    /// <param name="definitionId">The definition id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{definitionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid definitionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.GetAsync(definitionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Saves the definition's one draft; after a published version this creates the next version. The saver becomes the author.</summary>
    /// <param name="definitionId">The definition id.</param>
    /// <param name="request">The manifest.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionDraftSaved)]
    [HttpPut("{definitionId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> SaveDraft(Guid definitionId, [FromBody] SaveConnectorDraftHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var manifest = ManifestText(request.Manifest) ?? throw new AgentCatalogValidationException("MANIFEST_REQUIRED", "The manifest is required.");
        var versionId = await _service.SaveDraftAsync(definitionId, manifest, cancellationToken).ConfigureAwait(false);
        return Ok(new { definitionVersionId = versionId });
    });

    /// <summary>Kill switch: archives the definition and all of its versions (idempotent, single person).</summary>
    /// <param name="definitionId">The definition id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionArchived)]
    [HttpPost("{definitionId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Archive(Guid definitionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.ArchiveAsync(definitionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Reads one version with its manifest and its ETag (the token a publish must send as If-Match).</summary>
    /// <param name="definitionVersionId">The version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("versions/{definitionVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetVersion(Guid definitionVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _service.GetVersionAsync(definitionVersionId, cancellationToken).ConfigureAwait(false);
        SetVersionETag(version.RowVersion);
        return Ok(version);
    });

    /// <summary>Exports one version's stored manifest as JSON (nothing but the manifest: no ids, no tenant).</summary>
    /// <param name="definitionVersionId">The version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("versions/{definitionVersionId:guid}/export")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Export(Guid definitionVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Content(await _service.ExportAsync(definitionVersionId, cancellationToken).ConfigureAwait(false), "application/json"));

    /// <summary>Publishes a draft version (maker-checker). Needs connectors.publish and If-Match; the author is refused (403 MAKER_CHECKER).</summary>
    /// <remarks>Missing If-Match is 428, malformed 400, stale 409 (nothing changes).</remarks>
    /// <param name="definitionVersionId">The draft version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionVersionPublished)]
    [HttpPost("versions/{definitionVersionId:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> Publish(Guid definitionVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.PublishAsync(definitionVersionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Deprecates a Published version: existing tools keep running, new tools cannot pin it.</summary>
    /// <param name="definitionVersionId">The version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionVersionDeprecated)]
    [HttpPost("versions/{definitionVersionId:guid}/deprecate")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> Deprecate(Guid definitionVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.DeprecateAsync(definitionVersionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Kill switch: archives one version (idempotent). Tools pinning it stop running and promotion is refused.</summary>
    /// <param name="definitionVersionId">The version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionVersionArchived)]
    [HttpPost("versions/{definitionVersionId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ArchiveVersion(Guid definitionVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _service.ArchiveVersionAsync(definitionVersionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Imports an OpenAPI 3 document (JSON or YAML) as a draft. Offline; GET and HEAD only; the result passes the validator or the errors are returned.</summary>
    /// <param name="request">The file text and where it lands.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionImported, Variant = "openapi")]
    [HttpPost("import/openapi")]
    [ImportBodyLimit]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportOpenApi([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportOpenApiAsync(request.Content ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

    /// <summary>Imports a Postman collection v2.1 as a draft. Scripts, auth values, examples and hosts are dropped.</summary>
    /// <param name="request">The file text and where it lands.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionImported, Variant = "postman")]
    [HttpPost("import/postman")]
    [ImportBodyLimit]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportPostman([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportPostmanAsync(request.Content ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

    /// <summary>Imports a platform manifest as a draft; any id, tenant, status or author in the file is ignored.</summary>
    /// <param name="request">The manifest (as Content text or Manifest object) and where it lands.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionImported, Variant = "manifest")]
    [HttpPost("import/manifest")]
    [ImportBodyLimit]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportManifest([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportManifestAsync(request.Content ?? ManifestText(request.Manifest) ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

    /// <summary>
    /// Previews a file import WITHOUT storing anything (the wizard's file import): the same importer and limits as the import routes above, then the proposal (manifest, connection hint, skipped
    /// operations, warnings). No definition, version or job is created. Audited as a discovery request (kind ImportFile). 400 IMPORT_FORMAT_INVALID, IMPORT_TOO_LARGE, a parser code or MANIFEST_INVALID.
    /// </summary>
    /// <param name="request">The format (openapi, postman or manifest) and the file text.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [NotAudited("Preview only: parses the submitted document and returns the would-be definition; nothing is stored or published.")]
    [HttpPost("import/preview")]
    [ImportBodyLimit]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> PreviewImport([FromBody] ConnectorImportPreviewHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _imports.PreviewFileAsync(request.Format ?? string.Empty, request.Content ?? ManifestText(request.Manifest) ?? string.Empty, cancellationToken).ConfigureAwait(false)));

    /// <summary>
    /// Queues an import of a spec BY URL for the Runner (this host never fetches). 202 with the Pending job. 400 IMPORT_URL_INVALID, IMPORT_URL_SIGNED (a signed or credentialed link) or IMPORT_FORMAT_INVALID;
    /// 409 IMPORT_ALREADY_OPEN; 429 IMPORT_RATE_LIMITED. Every request and refusal is audited (host only).
    /// </summary>
    /// <param name="request">The format (openapi or postman), the https link and optionally the connection.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.discovery.requested")]
    [HttpPost("import/url")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportByUrl([FromBody] ImportByUrlHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var job = await _imports.RequestAsync(new SpecImportRequest(request.Format ?? string.Empty, request.Url ?? string.Empty, request.ConnectionId), cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connector-definitions/import/url/{job.JobId}", job);
    });

    /// <summary>Reads the caller's own import job: status, outcome code and, once Completed, the proposed manifest, the importer's hint, warnings and skipped operations. Another user's job is a 404.</summary>
    /// <param name="jobId">The job id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("import/url/{jobId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> GetImportJob(Guid jobId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _imports.GetAsync(jobId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Turns a Completed import job into a Draft definition version AS THE REQUESTING USER (the same validator and author rules as a file import) and removes the job.</summary>
    /// <param name="jobId">The job id.</param>
    /// <param name="request">Where the draft lands (an existing definition, or the identity of a new one).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.DefinitionImportAccepted)]
    [HttpPost("import/url/{jobId:guid}/accept")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> AcceptImport(Guid jobId, [FromBody] AcceptImportHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _imports.AcceptAsync(jobId, new ImportTarget(request?.DefinitionId, request?.Key, request?.DisplayName, request?.Description, request?.IconKey), cancellationToken).ConfigureAwait(false)));

    /// <summary>Maps the import body to the import target (the destination fields only).</summary>
    private static ImportTarget Target(ConnectorImportHttpRequest r) => new(r.DefinitionId, r.Key, r.DisplayName, r.Description, r.IconKey);

    /// <summary>Reads a manifest sent as a JSON object or as JSON text.</summary>
    /// <param name="manifest">The body element.</param>
    /// <returns>The manifest text, or null when none was sent.</returns>
    private static string? ManifestText(System.Text.Json.JsonElement? manifest) => manifest switch
    {
        null => null,
        { ValueKind: System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined } => null,
        { ValueKind: System.Text.Json.JsonValueKind.String } text => text.GetString(),
        { } element => element.GetRawText(),
    };
}
