// File: RunsController.cs
// Translates HTTP <-> IWorkflowRunService calls only - no business logic lives here, per
// component-technical-specification.md §3's own SOLID/SRP text and this chunk's Do-not list
// ("Do not put workflow business logic in a controller - it calls IWorkflowRunService").

using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for starting and reading workflow runs.</summary>
[ApiController]
[Route("api/v1/runs")]
[Authorize]
public sealed class RunsController : ControllerBase
{
    /// <summary>Holds the actual orchestration-triggering logic; this controller never bypasses it.</summary>
    private readonly IWorkflowRunService _runService;
    /// <summary>Rejects a malformed <see cref="StartRunHttpRequest"/> before it reaches <see cref="_runService"/>.</summary>
    private readonly IValidator<StartRunHttpRequest> _startRunValidator;

    /// <summary>Creates the controller over the application-layer run service and its request validator.</summary>
    /// <param name="runService">Holds the actual orchestration-triggering logic; this controller never bypasses it.</param>
    /// <param name="startRunValidator">Rejects a malformed <see cref="StartRunHttpRequest"/> before it reaches <paramref name="runService"/> (OWASP A03/input validation).</param>
    public RunsController(IWorkflowRunService runService, IValidator<StartRunHttpRequest> startRunValidator)
    {
        _runService = runService;
        _startRunValidator = startRunValidator;
    }

    /// <summary>
    /// Starts a new run of a workflow's promoted version.
    /// </summary>
    /// <param name="request">Workflow id and input payload. Validated by <c>StartRunHttpRequestValidator</c> before reaching this action.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting for the run to be accepted.</param>
    /// <returns>202 Accepted with the new run's id, or a mapped error status.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the tenant server-side from AgentPlatform.MultiTenancy's ambient
    ///    ITenantContextAccessor.Current (populated by TenantResolutionMiddleware from the
    ///    validated tenant_id claim) - NEVER from the request body, per OWASP A01 and this
    ///    chunk's own Definition of Done.
    /// 2. Map the wire-level StartRunHttpRequest into Application's StartRunRequest and call
    ///    IWorkflowRunService.StartRunAsync.
    /// 3. Map WorkflowNotPromotedException to 404, RunQuotaExceededException to 429 - never a
    ///    generic 500 for an expected business outcome.
    /// 4. Return 202 Accepted with a Location header pointing at the new run's status endpoint -
    ///    dispatch is fire-and-forget from the caller's perspective.
    /// </remarks>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanStartRun)]
    [ServiceFilter(typeof(IdempotencyKeyActionFilter))]
    public async Task<IActionResult> StartRun([FromBody] StartRunHttpRequest request, CancellationToken cancellationToken)
    {
        var validation = await _startRunValidator.ValidateAsync(request, cancellationToken).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            foreach (var error in validation.Errors)
            {
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            }

            return ValidationProblem(ModelState);
        }

        var tenantId = ResolveTenantId();
        WorkflowId.TryParse(request.WorkflowId, out var workflowId);

        try
        {
            var runId = await _runService
                .StartRunAsync(new StartRunRequest(workflowId, request.InputPayloadJson), tenantId)
                .ConfigureAwait(false);

            return Accepted($"/api/v1/runs/{runId}", new StartRunHttpResponse(runId.ToString()));
        }
        catch (WorkflowNotPromotedException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (RunQuotaExceededException ex)
        {
            return Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ex.Message);
        }
    }

    /// <summary>
    /// Reads current status and metadata for a run, tenant-scoped.
    /// </summary>
    /// <param name="runId">The run to read.</param>
    /// <returns>200 with the run's current summary, or 404 if it does not exist for this tenant.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the tenant server-side, identically to StartRun.
    /// 2. Call IWorkflowRunService.GetRunAsync; map RunNotFoundException to 404 - a run belonging
    ///    to a different tenant is reported identically to one that does not exist at all, never
    ///    leaking cross-tenant existence.
    /// </remarks>
    [HttpGet("{runId}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetRun(string runId)
    {
        var tenantId = ResolveTenantId();

        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Run '{runId}' was not found.");
        }

        try
        {
            var summary = await _runService.GetRunAsync(parsedRunId, tenantId).ConfigureAwait(false);
            return Ok(ToHttpResponse(summary));
        }
        catch (RunNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Resolves the calling tenant from the ambient, claims-populated Multi-Tenancy accessor.</summary>
    /// <returns>This component's own local <see cref="TenantId"/>, converted from the real Multi-Tenancy library's value.</returns>
    private TenantId ResolveTenantId() =>
        new(HttpContext.RequestServices
            .GetRequiredService<AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor>()
            .Current.Value);

    /// <summary>Maps an Application-level <see cref="RunSummary"/> into its wire contract.</summary>
    /// <param name="summary">The run summary returned by <see cref="IWorkflowRunService.GetRunAsync"/>.</param>
    /// <returns>The equivalent <see cref="RunSummaryHttpResponse"/>.</returns>
    private static RunSummaryHttpResponse ToHttpResponse(RunSummary summary) => new(
        summary.RunId.ToString(),
        summary.Status.ToString(),
        summary.WorkflowVersionId.ToString(),
        summary.StartedAt,
        summary.CompletedAt,
        summary.OutputPayloadJson);
}
