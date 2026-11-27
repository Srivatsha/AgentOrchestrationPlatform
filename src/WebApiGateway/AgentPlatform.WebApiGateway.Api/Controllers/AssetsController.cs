// File: AssetsController.cs
// Route authorization (build-platform-api-consolidation): every write declares the SAME permission code the service checks inside (defence in depth; the service check stays). Reads stay authenticated-only because no *.view code exists and the service scopes what each member sees.
// Added 2026-10-29 (Tier 5). Translates HTTP <-> the real Assets Service (Tier 4) calls -
// authorization (assets.manage) is enforced inside IAssetWriter itself. See ProjectsController.cs's
// header for why this returns Application DTOs directly. Upsert dispatches to the one typed
// IAssetWriter method matching the request's AssetTypeName - never a generic "write whatever
// value is present" path, so a caller can't smuggle a value into the wrong column.
// 2026-11-07 (build-console-module-fixes G11/G14): CreateOnly in the body selects the no-overwrite
// IAssetCreator; invalid input maps to 400, a taken name to 409.
// 2026-11-11 (build-asset-secrets): IsSecret on the request; list items carry isSecret/valueWithheld and
// never a secret value; a secret Text value is write-only. Revision 1: a missing isSecret keeps the stored
// flag (only an explicit false turns it off), and a secret value must be at least 8 characters (400).
// 2026-11-26 (build-project-connections D5, D7): a Credential request may carry CredentialKind (absent keeps the stored kind; "" or "NotStated" clears it; UsernamePassword, Microsoft365App, ApiCredential set it;
// anything else is 400), and a write that would change the pair or kind of, replace or delete a Credential asset a live project link uses is 409 CREDENTIAL_ASSET_LINKED with the connection names.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using System.Text.Json;
using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Assets module: list, create/update, and delete typed config values.</summary>
[ApiController]
[Route("api/v1/assets")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class AssetsController : ControllerBase
{
    private readonly IAssetManagementReader _reader;
    private readonly IAssetWriter _writer;
    private readonly IAssetCreator _creator;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IAssetStore? _store;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Lists assets.</param>
    /// <param name="writer">Writes assets (upsert, delete).</param>
    /// <param name="creator">Creates assets without overwriting.</param>
    /// <param name="projectAccess">Per-request project membership: assets of projects the caller is not a member of are hidden.</param>
    /// <param name="store">The tenant-scoped asset store, used ONLY to find the asset id for the audit record (build-platform-audit PA-F09); optional.</param>
    public AssetsController(IAssetManagementReader reader, IAssetWriter writer, IAssetCreator creator, CallerProjectAccess projectAccess, IAssetStore? store = null)
    {
        _reader = reader;
        _writer = writer;
        _creator = creator;
        _projectAccess = projectAccess;
        _store = store;
    }

    /// <summary>Lists assets visible to the ambient tenant, optionally narrowed to one project via
    /// <c>?projectId=</c> (added 2026-10-30, flat project scoping). Credential-type rows never
    /// carry a value. Returns <c>{ items, totalCount, page, pageSize }</c> (<c>page</c> default 1, <c>pageSize</c> 1 to 100, default 25),
    /// newest-updated first, counted after the project-membership filter. <c>?sharedOnly=true</c> lists only tenant-wide assets (the Shared view).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? projectId, [FromQuery] int? page = null, [FromQuery] int? pageSize = null, [FromQuery] bool sharedOnly = false)
    {
        // Project membership is passed INTO the data query (null = tenant Admin, unrestricted), so the count and the page
        // both exclude projects the caller cannot reach; a project filter the caller cannot reach yields an empty page.
        var (number, size) = AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.Normalize(page, pageSize);
        var filter = await _projectAccess.GetListFilterAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        var result = await _reader.ListAssetsPageAsync(projectId, sharedOnly, filter, number, size).ConfigureAwait(false);
        return Ok(AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse.From(result.Items, result.TotalCount, number, size));
    }

    /// <summary>Creates or updates one asset. Requires <c>assets.manage</c>; dispatches to the one
    /// typed writer method matching <see cref="UpsertAssetRequest.AssetTypeName"/>.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Pick the writer: <c>CreateOnly == true</c> uses the create-only IAssetCreator (a taken name
    ///    is a 409, never an overwrite); anything else is an edit and uses IAssetWriter's upsert.
    /// 2. Validate the typed value: a missing Integer, an unparsable or missing Json, and a blank name
    ///    or credential field are a 400, never a silent 0, "{}", or unhandled exception.
    /// 3. Map Domain exceptions: authorization 403, unknown project 404, name taken 409, bad input 400.
    /// Audit (build-platform-audit): the asset id when the asset exists (looked up before the write, and again after a create); the unsalted name digest
    /// only when no id exists (a refused create, PA-F09). The value, secret or not, is never recorded.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AssetUpserted)]
    [HttpPut]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAssets)]
    public async Task<IActionResult> Upsert([FromBody] UpsertAssetRequest request)
    {
        var create = request.CreateOnly == true;
        var outcome = await UpsertCoreAsync(request, create).ConfigureAwait(false);
        await NoteAssetAsync(request.Name, request.ProjectId).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Records which asset an audited write was about (PA-F09): its id when it exists, otherwise the name digest.</summary>
    /// <param name="name">The asset name from the request or route.</param>
    /// <param name="projectId">The project scope, or null for tenant level.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Nothing for a blank name.
    /// 2. An id already noted (the pre-write lookup) wins; otherwise look the asset up in the tenant-scoped store (the ambient tenant filter applies).
    /// 3. Found: set "assetId" and withhold "nameSha256". Not found (or the lookup failed): set the digest, the only identity a never-created asset has.
    /// </remarks>
    private async Task NoteAssetAsync(string? name, Guid? projectId)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        var facts = HttpContext.AuditFacts();
        if (facts.Values.TryGetValue("assetId", out var noted) && noted is Guid)
        {
            return;
        }

        if (await FindAssetIdAsync(name, projectId).ConfigureAwait(false) is { } id)
        {
            facts.Set("assetId", id).Withhold("nameSha256");
        }
        else
        {
            facts.Set("nameSha256", EndpointAuditHttpExtensions.Digest(name));
        }
    }

    /// <summary>Finds an asset's id in the tenant-scoped store, for the audit record only (never returned to the caller).</summary>
    /// <param name="name">The asset name.</param>
    /// <param name="projectId">The project scope, or null for tenant level.</param>
    /// <returns>The id, or null when the asset does not exist, no store is available, or the lookup failed.</returns>
    private async Task<Guid?> FindAssetIdAsync(string name, Guid? projectId)
    {
        if (_store is null)
        {
            return null;
        }

        try
        {
            return (await _store.FindAsync(projectId, name).ConfigureAwait(false))?.AssetId.Value;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The body of <see cref="Upsert"/>: the typed dispatch and the error mapping (see its remarks).</summary>
    /// <param name="request">The request.</param>
    /// <param name="create">Whether the request is create-only.</param>
    /// <returns>The answer.</returns>
    private async Task<IActionResult> UpsertCoreAsync(UpsertAssetRequest request, bool create)
    {

        // Null (field absent) means "keep the asset's current flag"; only an explicit false turns it off.
        var isSecret = request.IsSecret;
        if (isSecret == true && request.AssetTypeName != "Text")
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only a Text asset can be secret.");
        }

        try
        {
            // Project membership for a write into a project is enforced in the Assets service through its project validator
            // (after the persona check, so a caller without the permission still gets 403): a hidden project is the same 404 as a missing one.
            switch (request.AssetTypeName)
            {
                case "Text":
                    // TextValue is passed as sent (null when omitted): the store decides keep-value,
                    // flag-off and secret-needs-value against the stored row. The value is never echoed.
                    await (create
                        ? _creator.CreateTextAsync(request.Name, request.ProjectId, request.TextValue, isSecret)
                        : _writer.UpsertTextAsync(request.Name, request.ProjectId, request.TextValue, isSecret)).ConfigureAwait(false);
                    break;
                case "Integer":
                    if (request.IntegerValue is null)
                    {
                        return Problem(statusCode: StatusCodes.Status400BadRequest, title: "An Integer asset needs a whole-number value.");
                    }

                    await (create
                        ? _creator.CreateIntegerAsync(request.Name, request.ProjectId, request.IntegerValue.Value)
                        : _writer.UpsertIntegerAsync(request.Name, request.ProjectId, request.IntegerValue.Value)).ConfigureAwait(false);
                    break;
                case "Bool":
                    if (request.BoolValue is null)
                    {
                        return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A Bool asset needs a true or false value.");
                    }

                    await (create
                        ? _creator.CreateBoolAsync(request.Name, request.ProjectId, request.BoolValue.Value)
                        : _writer.UpsertBoolAsync(request.Name, request.ProjectId, request.BoolValue.Value)).ConfigureAwait(false);
                    break;
                case "Json":
                    JsonDocument document;
                    try
                    {
                        document = JsonDocument.Parse(request.JsonValue ?? string.Empty);
                    }
                    catch (JsonException)
                    {
                        return Problem(statusCode: StatusCodes.Status400BadRequest, title: "A Json asset needs a valid JSON value.");
                    }

                    using (document)
                    {
                        await (create
                            ? _creator.CreateJsonAsync(request.Name, request.ProjectId, document)
                            : _writer.UpsertJsonAsync(request.Name, request.ProjectId, document)).ConfigureAwait(false);
                    }

                    break;
                case "Credential":
                    // build-project-connections D5: a request that states no kind (field absent) keeps the stored kind through the original calls; "" or "NotStated" clears it.
                    await (request.CredentialKind is null
                        ? (create
                            ? _creator.CreateCredentialPointerAsync(request.Name, request.ProjectId, request.CredentialTargetType ?? string.Empty, request.CredentialScopeName ?? string.Empty)
                            : _writer.UpsertCredentialPointerAsync(request.Name, request.ProjectId, request.CredentialTargetType ?? string.Empty, request.CredentialScopeName ?? string.Empty))
                        : (create
                            ? _creator.CreateCredentialPointerAsync(request.Name, request.ProjectId, request.CredentialTargetType ?? string.Empty, request.CredentialScopeName ?? string.Empty, request.CredentialKind)
                            : _writer.UpsertCredentialPointerAsync(request.Name, request.ProjectId, request.CredentialTargetType ?? string.Empty, request.CredentialScopeName ?? string.Empty, request.CredentialKind))).ConfigureAwait(false);
                    break;
                default:
                    return Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Unrecognized assetTypeName '{request.AssetTypeName}'.");
            }

            return NoContent();
        }
        catch (AssetAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (AssetProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (AssetAlreadyExistsException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (CredentialAssetLinkedException ex)
        {
            return LinkedProblem(ex);
        }
        catch (AssetInvalidInputException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
    }

    /// <summary>Deletes an asset by name and optional project scope. Requires <c>assets.manage</c>.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Audit (PA-F09): find the asset's id BEFORE the delete and record it; with no such asset, record the name digest instead.
    /// 2. Delete through the writer; map authorization to 403 and an unknown project to 404.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AssetDeleted)]
    [HttpDelete("{name}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAssets)]
    public async Task<IActionResult> Delete(string name, [FromQuery] Guid? projectId)
    {
        await NoteAssetAsync(name, projectId).ConfigureAwait(false);
        try
        {
            await _writer.DeleteAsync(name, projectId).ConfigureAwait(false);
            return NoContent();
        }
        catch (AssetAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (AssetProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (CredentialAssetLinkedException ex)
        {
            return LinkedProblem(ex);
        }
    }

    /// <summary>The 409 of a Credential asset a live project link uses (D7): code CREDENTIAL_ASSET_LINKED and the connection names; the audited record carries the code.</summary>
    /// <param name="ex">The refusal.</param>
    /// <returns>The problem result.</returns>
    private IActionResult LinkedProblem(CredentialAssetLinkedException ex)
    {
        HttpContext.AuditFacts().Deny("CREDENTIAL_ASSET_LINKED");
        var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status409Conflict, title: "This login is used by project links.", detail: ex.Message);
        problem.Extensions["code"] = "CREDENTIAL_ASSET_LINKED";
        problem.Extensions["connections"] = ex.ConnectionNames;
        return new ObjectResult(problem) { StatusCode = StatusCodes.Status409Conflict };
    }
}

/// <summary>Wire request for <see cref="AssetsController.Upsert"/>. Exactly one of the typed value
/// fields is meaningful, selected by <see cref="AssetTypeName"/> - never inferred from which field
/// happens to be non-null. <see cref="IsSecret"/> (build-asset-secrets, Text only): true makes the value write-only;
/// on an edit, omitting <c>TextValue</c> keeps the stored value of an asset that stays secret, and turning
/// the flag off needs a <c>TextValue</c> in the same request (400 otherwise). A missing (null) <c>IsSecret</c> on an edit keeps the
/// stored flag; only an explicit false turns it off; a new asset with no flag is not secret. <see cref="CredentialKind"/> (Credential only): UsernamePassword, Microsoft365App, ApiCredential, or empty / NotStated to clear; absent keeps the stored kind. A secret value must be at least 8 characters (400). <see cref="CreateOnly"/> (added 2026-11-07, G11) true means "create, and
/// refuse with 409 if the name is taken at that scope"; null or false is an edit (upsert).</summary>
public sealed record UpsertAssetRequest(
    string Name,
    Guid? ProjectId,
    string AssetTypeName,
    string? TextValue,
    long? IntegerValue,
    bool? BoolValue,
    string? JsonValue,
    string? CredentialTargetType,
    string? CredentialScopeName,
    bool? CreateOnly = null,
    bool? IsSecret = null,
    string? CredentialKind = null);
