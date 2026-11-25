// File: CatalogControllerBase.cs
// Shared exception-to-HTTP mapping for the Agent Catalog controllers. The controllers hold no business
// logic: they call the catalog's application services and this base turns the Domain exceptions into
// status codes.
//   404  AgentCatalogNotFoundException: a missing record and another tenant's record are the SAME
//        exception with the SAME body, so a cross-tenant probe learns nothing.
//   403  AgentCatalogAuthorizationException (the service re-checked a permission).
//   400  AgentCatalogValidationException (the message lists the problems; never a submitted secret). When the exception
//        carries a machine-readable Code (OPERATION_NOT_AVAILABLE), the problem body adds it as the "code" member.
//   409  AgentCatalogConflictException (including a stale If-Match on publish) and
//        AgentCatalogMakerCheckerException (the status the Registry also uses for its maker-checker refusal).
//   428  AgentCatalogPreconditionRequiredException (publish without an If-Match header).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Base class mapping Agent Catalog Domain exceptions to HTTP problem responses.</summary>
public abstract class CatalogControllerBase : ControllerBase
{
    /// <summary>The one 404 body used for every missing or foreign record.</summary>
    protected IActionResult NotFoundProblem() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");

    /// <summary>Header name for the version's concurrency token on read.</summary>
    protected const string ETagHeader = "ETag";

    /// <summary>Writes the version's token as a strong ETag header on the response.</summary>
    /// <param name="rowVersion">The version's RowVersion token (16 hex characters).</param>
    protected void SetVersionETag(string rowVersion) => Response.Headers[ETagHeader] = "\"" + rowVersion + "\"";

    /// <summary>Reads the If-Match header as the version token the client reviewed.</summary>
    /// <returns>The unquoted token, or null when no If-Match header was sent.</returns>
    /// <exception cref="AgentCatalogValidationException">When the header holds a list, a weak validator or a wildcard.</exception>
    /// <remarks>
    /// Steps:
    /// 1. No header (or an empty one) returns null; the writer turns that into 428.
    /// 2. More than one value, a weak validator (W/) or "*" is malformed (400): a wildcard would skip the check.
    /// 3. Strip one pair of surrounding double quotes; the writer validates the rest strictly.
    /// </remarks>
    protected string? ReadIfMatchToken()
    {
        var values = Request.Headers.IfMatch;
        if (values.Count == 0 || (values.Count == 1 && string.IsNullOrWhiteSpace(values[0])))
        {
            return null;
        }

        var raw = values.Count == 1 ? values[0]!.Trim() : null;
        if (raw is null || raw == "*" || raw.StartsWith("W/", StringComparison.OrdinalIgnoreCase) || raw.Contains(','))
        {
            throw new AgentCatalogValidationException("The If-Match value must be the version's row version: 16 hexadecimal characters.");
        }

        return raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"' ? raw[1..^1] : raw;
    }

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
        catch (ConnectorMakerCheckerException ex)
        {
            // build-connector-framework (C4, C18): the author cannot publish or activate their own content: 403 with code MAKER_CHECKER.
            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
            problem.Extensions["code"] = "MAKER_CHECKER";
            return new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
        }
        catch (ConnectorRateLimitedException ex)
        {
            var limited = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status429TooManyRequests, title: ex.Message);
            if (ex.Code is not null)
            {
                limited.Extensions["code"] = ex.Code;
            }

            return new ObjectResult(limited) { StatusCode = StatusCodes.Status429TooManyRequests };
        }
        catch (AgentCatalogValidationException ex)
        {
            var problem = ProblemDetailsFactory.CreateProblemDetails(
                HttpContext, statusCode: StatusCodes.Status400BadRequest, title: "The request is invalid.", detail: ex.Message);
            if (ex.Code is not null)
            {
                problem.Extensions["code"] = ex.Code;
            }

            if (ex.Details is not null)
            {
                // Coded problems with masked JSON paths (connector manifests and connections); never a submitted value.
                problem.Extensions["errors"] = ex.Details.Select(d => new { code = d.Code, path = d.Path, message = d.Message }).ToList();
            }

            return new ObjectResult(problem) { StatusCode = StatusCodes.Status400BadRequest };
        }
        catch (AgentCatalogPreconditionRequiredException ex)
        {
            return Problem(statusCode: StatusCodes.Status428PreconditionRequired, title: ex.Message);
        }
        catch (AgentCatalogMakerCheckerException ex)
        {
            HttpContext.AuditFacts().Deny("MAKER_CHECKER"); // build-platform-audit (T2): the refusal's reason on the audited record
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (AgentCatalogToolsNotReadyException ex)
        {
            // build-starter-agents (phase 2, rev 2): the refusal is audited Denied with its code, like the maker-checker refusal; the tools are ids and names only.
            HttpContext.AuditFacts().Deny(ex.Code);
            var notReady = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status409Conflict, title: ex.Message);
            notReady.Extensions["code"] = ex.Code;
            notReady.Extensions["tools"] = ex.Tools.Select(t => new { toolId = t.ToolId, name = t.Name }).ToList();
            return new ObjectResult(notReady) { StatusCode = StatusCodes.Status409Conflict };
        }
        catch (AgentCatalogConflictException ex)
        {
            var conflict = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: StatusCodes.Status409Conflict, title: ex.Message);
            if (ex.Code is not null)
            {
                conflict.Extensions["code"] = ex.Code;
            }

            return new ObjectResult(conflict) { StatusCode = StatusCodes.Status409Conflict };
        }
    }
}
