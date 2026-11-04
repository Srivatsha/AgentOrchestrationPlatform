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
    /// <summary>Added 2026-10-30, for <see cref="ListRuns"/> only -- a reporting/list concern depends
    /// on the reader directly, per component-technical-specification.md §3's own ISP reasoning
    /// ("a reporting endpoint depends only on the reader"), not through <see cref="_runService"/>.</summary>
    private readonly IWorkflowRunReader _runReader;
    /// <summary>Added 2026-11-03, for <see cref="GetTimeline"/> only: builds the live run view's per-node read model.</summary>
    private readonly IRunTimelineService _timelineService;

    /// <summary>Creates the controller over the application-layer run service and its request validator.</summary>
    /// <param name="runService">Holds the actual orchestration-triggering logic; this controller never bypasses it.</param>
    /// <param name="startRunValidator">Rejects a malformed <see cref="StartRunHttpRequest"/> before it reaches <paramref name="runService"/> (OWASP A03/input validation).</param>
    /// <param name="runReader">Read-only access used only by <see cref="ListRuns"/>.</param>
    /// <param name="timelineService">Builds the per-node timeline served by <see cref="GetTimeline"/>.</param>
    public RunsController(IWorkflowRunService runService, IValidator<StartRunHttpRequest> startRunValidator, IWorkflowRunReader runReader, IRunTimelineService timelineService)
    {
        _runService = runService;
        _startRunValidator = startRunValidator;
        _runReader = runReader;
        _timelineService = timelineService;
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
    /// Added 2026-10-30: lists the ambient tenant's runs, newest-first. See
    /// IWorkflowRunReader.ListAsync's own remarks for why this does not reconcile every row
    /// against live DTF state the way GetRun does for one run.
    /// </summary>
    /// <param name="cursor">Opaque offset cursor from a previous page's response, or absent for the first page.</param>
    /// <param name="pageSize">Rows per page, clamped to [1, 200].</param>
    /// <param name="projectId">Added 2026-10-30 (flat project scoping): optional project filter.</param>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> ListRuns([FromQuery] string? cursor, [FromQuery] int pageSize = 50, [FromQuery] Guid? projectId = null)
    {
        var tenantId = ResolveTenantId();
        var clampedPageSize = Math.Clamp(pageSize, 1, 200);
        var offset = int.TryParse(cursor, out var parsedOffset) && parsedOffset >= 0 ? parsedOffset : 0;

        var runs = await _runReader.ListAsync(tenantId, clampedPageSize, offset, projectId).ConfigureAwait(false);
        var nextCursor = runs.Count == clampedPageSize ? (offset + clampedPageSize).ToString() : null;

        return Ok(new RunSummaryPageHttpResponse(runs.Select(ToHttpResponse).ToList(), nextCursor));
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

    /// <summary>
    /// Added 2026-11-03: the live run view's read model - run status plus what each node has
    /// actually done, from the engine's own history, and (for a run paused on a person) the pending
    /// approval with its SLA. Cheap enough for Studio to poll every couple of seconds.
    /// </summary>
    /// <param name="runId">The run to read.</param>
    /// <param name="cancellationToken">Signaled if the poller goes away.</param>
    /// <returns>200 with the timeline, or 404 if the run does not exist for this tenant (identical for another tenant's run).</returns>
    [HttpGet("{runId}/timeline")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetTimeline(string runId, CancellationToken cancellationToken)
    {
        var tenantId = ResolveTenantId();

        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Run '{runId}' was not found.");
        }

        try
        {
            var timeline = await _timelineService.GetTimelineAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            return Ok(new RunTimelineHttpResponse(
                timeline.RunId,
                timeline.Status,
                timeline.IsTerminal,
                timeline.Outcome,
                timeline.OutcomeSummary,
                timeline.FinalNodeId,
                timeline.StartedAt,
                timeline.CompletedAt,
                timeline.Nodes.Select(n => new RunNodeStepHttpResponse(
                    n.NodeId, n.NodeType, n.Visit, n.State.ToString(), n.StartedAt, n.CompletedAt, n.Summary, n.ErrorCategory, n.ErrorMessage)).ToList(),
                timeline.Approval is null
                    ? null
                    : new RunApprovalWaitHttpResponse(
                        timeline.Approval.ApprovalTaskId, timeline.Approval.NodeId, timeline.Approval.AssigneeRule,
                        timeline.Approval.CreatedAt, timeline.Approval.SlaDeadline, timeline.Approval.SlaDeadline < now),
                timeline.WaitingUntilUtc,
                timeline.HistoryAvailable));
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
