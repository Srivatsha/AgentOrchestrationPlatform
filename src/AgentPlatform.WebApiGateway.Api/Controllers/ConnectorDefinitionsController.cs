// File: ConnectorDefinitionsController.cs
// HTTP entry point for tenant-defined connector definitions (build-connector-framework, D1, D2, D12). No business logic here: every action
// calls IConnectorDefinitionService, and CatalogControllerBase turns its exceptions into status codes (404 for a missing or foreign id, the
// same body; 400 with the problem members code and errors for a manifest that fails validation; 403 with code MAKER_CHECKER when the author
// publishes; 409 for a stale If-Match; 428 for no If-Match). Permissions: reads agents.view; create, draft, import, deprecate, archive
// connectors.manage; publish connectors.publish with an If-Match header carrying the version's ETag. Tenant and user come only from the
// validated token. This is a different surface from api/v1/connectors, which stays the read-only built-in catalog.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Connector definitions and their versions: list, read, create, draft, import, export, publish, deprecate, archive.</summary>
[ApiController]
[Route("api/v1/connector-definitions")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectorDefinitionsController : CatalogControllerBase
{
    /// <summary>The route body limit for imports: 2 MiB (C14); a larger body is 413 before it is read.</summary>
    private const long ImportBodyLimit = 2 * 1024 * 1024;

    private readonly IConnectorDefinitionService _service;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The definition service.</param>
    public ConnectorDefinitionsController(IConnectorDefinitionService service) => _service = service;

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
    [HttpPost("import/openapi")]
    [RequestSizeLimit(ImportBodyLimit)]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportOpenApi([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportOpenApiAsync(request.Content ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

    /// <summary>Imports a Postman collection v2.1 as a draft. Scripts, auth values, examples and hosts are dropped.</summary>
    /// <param name="request">The file text and where it lands.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost("import/postman")]
    [RequestSizeLimit(ImportBodyLimit)]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportPostman([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportPostmanAsync(request.Content ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

    /// <summary>Imports a platform manifest as a draft; any id, tenant, status or author in the file is ignored.</summary>
    /// <param name="request">The manifest (as Content text or Manifest object) and where it lands.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost("import/manifest")]
    [RequestSizeLimit(ImportBodyLimit)]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> ImportManifest([FromBody] ConnectorImportHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _service.ImportManifestAsync(request.Content ?? ManifestText(request.Manifest) ?? string.Empty, Target(request), cancellationToken).ConfigureAwait(false)));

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
