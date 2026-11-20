// File: PromotionEndpoints.cs
// Minimal API endpoints over IPromotionService - promote and rollback, both behind
// TenantResolutionMiddleware. Neither endpoint accepts a request that could mutate a promoted
// version's GraphDocument - there is no route or field for one - which is this chunk's primary
// immutability guard at the Api boundary; WorkflowRegistryDbContext.SaveChangesAsync's own guard
// is the second, independent enforcement point (see that file's header), and the database
// trigger from build-data-model-migrations is the third. Both routes require workflows.promote
// (RequirePermission); maker-checker is still enforced by the promotion service for a permitted promoter.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WorkflowRegistry.Api.Audit;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
// The ASP.NET Core Web SDK's implicit usings pull in both Microsoft.AspNetCore.Hosting and
// Microsoft.Extensions.Hosting, each of which also declares an EnvironmentName type - an alias
// resolves the ambiguity in favor of this component's own value object.
using EnvironmentName = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.EnvironmentName;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the promote and rollback HTTP endpoints.</summary>
public static class PromotionEndpoints
{
    /// <summary>
    /// Registers this endpoint group against the application's route builder.
    /// </summary>
    /// <param name="app">The application to map endpoints onto.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapPromotionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/v1/workflows/versions/{versionId:guid}/promote", PromoteAsync).Audited(RegistryAuditEventTypes.VersionPromoted).RequirePermission(RegistryPermissions.Promote).RequireProjectAccess();
        app.MapPost("/api/v1/workflows/{workflowId:guid}/rollback", RollbackAsync).Audited(RegistryAuditEventTypes.WorkflowRolledBack).RequirePermission(RegistryPermissions.Promote).RequireProjectAccess();

        return app;
    }

    /// <summary>
    /// Handles <c>POST /api/v1/workflows/versions/{versionId}/promote</c>.
    /// </summary>
    /// <param name="versionId">The version to promote, from the route.</param>
    /// <param name="request">The target environment and approving user.</param>
    /// <param name="service">The injected <see cref="IPromotionService"/>.</param>
    /// <returns>204 on success; 404 if the version isn't visible to the current tenant; 400 for
    /// an invalid environment; 409 on a maker-checker violation.</returns>
    private static async Task<IResult> PromoteAsync(Guid versionId, PromoteHttpRequest request, HttpContext http, IPromotionService service)
    {
        // The approver is the validated caller - maker-checker compares it with the author, so a
        // body-supplied approver id (request.ApproverId, ignored) would let anyone approve as anyone.
        if (!CallerIdentity.TryGetUserId(http.User, out var approver))
        {
            return Results.Unauthorized();
        }

        RegistryAuditEventTypes.RecordEnvironment(http, request.Environment); // build-platform-audit: a fixed code, never free text

        EnvironmentName env;
        try
        {
            env = new EnvironmentName(request.Environment);
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await service.PromoteAsync(new WorkflowVersionId(versionId), env, approver).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (WorkflowVersionNotFoundException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (MakerCheckerViolationException ex)
        {
            return MakerCheckerProblem(ex);
        }
        catch (WorkflowVersionNotPromotableException ex)
        {
            return Results.Problem(
                title: ex.Message,
                statusCode: StatusCodes.Status422UnprocessableEntity,
                extensions: new Dictionary<string, object?> { ["code"] = "NOT_PROMOTABLE", ["issues"] = ex.Issues });
        }
    }

    /// <summary>
    /// Handles <c>POST /api/v1/workflows/{workflowId}/rollback</c>.
    /// </summary>
    /// <param name="workflowId">The workflow whose environment is being rolled back, from the route.</param>
    /// <param name="request">The environment and approving user.</param>
    /// <param name="service">The injected <see cref="IPromotionService"/>.</param>
    /// <returns>204 on success; 404 if there is no rollback target; 400 for an invalid
    /// environment; 409 on a maker-checker violation.</returns>
    private static async Task<IResult> RollbackAsync(Guid workflowId, RollbackHttpRequest request, HttpContext http, IPromotionService service)
    {
        if (!CallerIdentity.TryGetUserId(http.User, out var approver))
        {
            return Results.Unauthorized();
        }

        RegistryAuditEventTypes.RecordEnvironment(http, request.Environment); // build-platform-audit: a fixed code, never free text

        EnvironmentName env;
        try
        {
            env = new EnvironmentName(request.Environment);
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            await service.RollbackAsync(new WorkflowId(workflowId), env, approver).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (NoRollbackTargetException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (MakerCheckerViolationException ex)
        {
            return MakerCheckerProblem(ex);
        }
    }

    /// <summary>Renders a maker-checker rejection as a 409 ProblemDetails (title = the domain message,
    /// code = MAKER_CHECKER) so Studio can show the real reason rather than a generic failure.</summary>
    private static IResult MakerCheckerProblem(MakerCheckerViolationException ex) =>
        Results.Problem(
            title: ex.Message,
            statusCode: StatusCodes.Status409Conflict,
            extensions: new Dictionary<string, object?> { ["code"] = "MAKER_CHECKER" });
}
