// File: LlmControllerBase.cs
// Shared helpers for the LLM settings controllers: the validated tenant and user (from the token context,
// never a request parameter), the metadata mapping, and one place that maps the LLM Gateway's Domain
// exceptions to ProblemDetails. Messages come from the exceptions themselves, which never carry key
// material; the request body is never echoed into a response.
//   400 InvalidProviderKeyException, RoutingValidationException (value-free rule messages)
//   404 RouteNotFoundException
//   409 RouteAlreadyExistsException; ProviderKeyStorageNotConfiguredException (with category KeyStorageNotConfigured)

using System.Security.Claims;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;

using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Base class for the LLM settings controllers.</summary>
public abstract class LlmControllerBase : ControllerBase
{
    /// <summary>Resolves the ambient tenant and the caller; used by every action.</summary>
    protected readonly ITenantContextAccessor TenantContext;

    /// <summary>Creates the base.</summary>
    /// <param name="tenantContext">The ambient tenant accessor (populated from the validated token).</param>
    protected LlmControllerBase(ITenantContextAccessor tenantContext)
    {
        TenantContext = tenantContext;
    }

    /// <summary>The tenant of the validated token.</summary>
    protected Guid TenantId => TenantContext.Current.Value;

    /// <summary>The caller from the validated "sub" claim, never from the request body.</summary>
    /// <exception cref="InvalidOperationException">The authenticated request has no valid sub claim.</exception>
    protected Guid UserId
    {
        get
        {
            var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
            return Guid.TryParse(sub, out var userId) && userId != Guid.Empty
                ? userId
                : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
        }
    }

    /// <summary>Maps key metadata to its wire shape.</summary>
    /// <param name="metadata">The metadata from the admin service.</param>
    /// <returns>The response record.</returns>
    protected static ProviderKeyMetadataHttpResponse ToResponse(ProviderKeyMetadata metadata) =>
        new(metadata.ProviderId, metadata.IsSet, metadata.Last4, metadata.UpdatedAt, metadata.UpdatedByUserId, metadata.StorageKind);

    /// <summary>The one 404 body for a missing or foreign resource.</summary>
    /// <returns>A 404 problem.</returns>
    protected IActionResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");

    /// <summary>Runs an action and maps the LLM Gateway's Domain exceptions to problem responses.</summary>
    /// <param name="action">The action body.</param>
    /// <returns>The action's result or the mapped problem.</returns>
    protected async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (InvalidProviderKeyException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The provider key request is not valid.", detail: ex.Message);
        }
        catch (RoutingValidationException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The routing request is not valid.", detail: ex.Message);
        }
        catch (RouteNotFoundException)
        {
            return NotFoundProblem();
        }
        catch (RouteAlreadyExistsException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (ProviderKeyStorageNotConfiguredException ex)
        {
            var details = new ProblemDetails
            {
                Status = StatusCodes.Status409Conflict,
                Title = "Provider key storage is not available on this server.",
                Detail = ex.Message
            };
            details.Extensions["category"] = ProviderKeyStorageNotConfiguredException.Category;
            return new ObjectResult(details) { StatusCode = StatusCodes.Status409Conflict };
        }
    }
}
