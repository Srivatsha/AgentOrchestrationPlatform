// File: CatalogControllerBase.cs
// Shared exception-to-HTTP mapping for the Agent Catalog controllers. The controllers hold no business
// logic: they call the catalog's application services and this base turns the Domain exceptions into
// status codes.
//   404  AgentCatalogNotFoundException: a missing record and another tenant's record are the SAME
//        exception with the SAME body, so a cross-tenant probe learns nothing.
//   403  AgentCatalogAuthorizationException (the service re-checked a permission).
//   400  AgentCatalogValidationException (the message lists the problems; never a submitted secret).
//   409  AgentCatalogConflictException and AgentCatalogMakerCheckerException (the status the Registry
//        also uses for its maker-checker refusal).

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Base class mapping Agent Catalog Domain exceptions to HTTP problem responses.</summary>
public abstract class CatalogControllerBase : ControllerBase
{
    /// <summary>The one 404 body used for every missing or foreign record.</summary>
    protected IActionResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");

    /// <summary>Runs an action and maps the catalog's Domain exceptions to problem responses.</summary>
    /// <param name="action">The controller action body.</param>
    /// <returns>The action's result, or the mapped problem.</returns>
    protected async Task<IActionResult> RunAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (AgentCatalogNotFoundException)
        {
            return NotFoundProblem();
        }
        catch (AgentCatalogAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (AgentCatalogValidationException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The request is invalid.", detail: ex.Message);
        }
        catch (AgentCatalogMakerCheckerException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (AgentCatalogConflictException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }
}
