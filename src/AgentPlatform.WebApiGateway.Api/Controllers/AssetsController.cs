// File: AssetsController.cs
// Added 2026-10-29 (Tier 5). Translates HTTP <-> the real Assets Service (Tier 4) calls -
// authorization (assets.manage) is enforced inside IAssetWriter itself. See ProjectsController.cs's
// header for why this returns Application DTOs directly. Upsert dispatches to the one typed
// IAssetWriter method matching the request's AssetTypeName - never a generic "write whatever
// value is present" path, so a caller can't smuggle a value into the wrong column.

using System.Text.Json;
using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Assets module: list, create/update, and delete typed config values.</summary>
[ApiController]
[Route("api/v1/assets")]
[Authorize]
public sealed class AssetsController : ControllerBase
{
    private readonly IAssetManagementReader _reader;
    private readonly IAssetWriter _writer;

    /// <summary>Creates the controller.</summary>
    public AssetsController(IAssetManagementReader reader, IAssetWriter writer)
    {
        _reader = reader;
        _writer = writer;
    }

    /// <summary>Lists assets visible to the ambient tenant, optionally narrowed to one project via
    /// <c>?projectId=</c> (added 2026-10-30, flat project scoping). Credential-type rows never
    /// carry a value.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? projectId) => Ok(await _reader.ListAssetsAsync(projectId).ConfigureAwait(false));

    /// <summary>Creates or updates one asset. Requires <c>assets.manage</c>; dispatches to the one
    /// typed IAssetWriter method matching <see cref="UpsertAssetRequest.AssetTypeName"/>.</summary>
    [HttpPut]
    public async Task<IActionResult> Upsert([FromBody] UpsertAssetRequest request)
    {
        try
        {
            switch (request.AssetTypeName)
            {
                case "Text":
                    await _writer.UpsertTextAsync(request.Name, request.ProjectId, request.TextValue ?? string.Empty).ConfigureAwait(false);
                    break;
                case "Integer":
                    await _writer.UpsertIntegerAsync(request.Name, request.ProjectId, request.IntegerValue ?? 0).ConfigureAwait(false);
                    break;
                case "Bool":
                    await _writer.UpsertBoolAsync(request.Name, request.ProjectId, request.BoolValue ?? false).ConfigureAwait(false);
                    break;
                case "Json":
                    await _writer.UpsertJsonAsync(request.Name, request.ProjectId, JsonDocument.Parse(request.JsonValue ?? "{}")).ConfigureAwait(false);
                    break;
                case "Credential":
                    await _writer.UpsertCredentialPointerAsync(request.Name, request.ProjectId, request.CredentialTargetType ?? string.Empty, request.CredentialScopeName ?? string.Empty).ConfigureAwait(false);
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
    }

    /// <summary>Deletes an asset by name and optional project scope. Requires <c>assets.manage</c>.</summary>
    [HttpDelete("{name}")]
    public async Task<IActionResult> Delete(string name, [FromQuery] Guid? projectId)
    {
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
    }
}

/// <summary>Wire request for <see cref="AssetsController.Upsert"/>. Exactly one of the typed value
/// fields is meaningful, selected by <see cref="AssetTypeName"/> - never inferred from which field
/// happens to be non-null.</summary>
public sealed record UpsertAssetRequest(
    string Name,
    Guid? ProjectId,
    string AssetTypeName,
    string? TextValue,
    long? IntegerValue,
    bool? BoolValue,
    string? JsonValue,
    string? CredentialTargetType,
    string? CredentialScopeName);
