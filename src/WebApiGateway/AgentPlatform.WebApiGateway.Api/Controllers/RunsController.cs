// File: RunsController.cs
// Translates HTTP <-> IWorkflowRunService calls only - no business logic lives here, per
// component-technical-specification.md §3's own SOLID/SRP text and this chunk's Do-not list
// ("Do not put workflow business logic in a controller - it calls IWorkflowRunService").

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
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

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using RunStepsQuery = AgentPlatform.WebApiGateway.Application.Models.RunStepsQuery;
using RunStepsService = AgentPlatform.WebApiGateway.Application.Services.RunStepsService;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for starting and reading workflow runs.</summary>
[ApiController]
[Route("api/v1/runs")]
[AuthorizeCaller(PrincipalKind.User)]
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
    /// <summary>Added 2026-11-04 (section 22): asks the Runner to end a run cooperatively.</summary>
    private readonly IWorkflowRunCanceller _canceller;
    /// <summary>Added 2026-11-04 (section 22): starts a new run from an earlier one.</summary>
    private readonly IWorkflowRunRerunner _rerunner;
    /// <summary>Per-request project membership (build-admin-users): a run is reachable only through a project the caller is a member of, or as a tenant Admin.</summary>
    private readonly CallerProjectAccess _projectAccess;
    /// <summary>Cheap run-to-project lookup used to gate single-run routes before any run data is read.</summary>
    private readonly IRunListStore _runStore;
    /// <summary>Resolves the project of the workflow being started.</summary>
    private readonly IWorkflowProjectReader _workflowProjects;
    /// <summary>Creates the controller over the application-layer run service and its request validator.</summary>
    /// <param name="runService">Holds the actual orchestration-triggering logic; this controller never bypasses it.</param>
    /// <param name="startRunValidator">Rejects a malformed <see cref="StartRunHttpRequest"/> before it reaches <paramref name="runService"/> (OWASP A03/input validation).</param>
    /// <param name="runReader">Read-only access used only by <see cref="ListRuns"/>.</param>
    /// <param name="timelineService">Builds the per-node timeline served by <see cref="GetTimeline"/>.</param>
    /// <param name="canceller">Requests cooperative cancellation (section 22).</param>
    /// <param name="rerunner">Starts a run again from an earlier one (section 22).</param>
    /// <param name="projectAccess">Per-request project membership (build-admin-users): a run is reachable only through a project the caller is a member of, or as a tenant Admin.</param>
    /// <param name="runStore">Cheap run-to-project lookup used to gate single-run routes before any run data is read.</param>
    /// <param name="workflowProjects">Resolves the project of the workflow being started.</param>
    /// <param name="triggerVerifier">Identifies a trigger caller so it is recorded as TriggerId, not as a user (optional so existing callers compile).</param>
    public RunsController(
        IWorkflowRunService runService,
        IValidator<StartRunHttpRequest> startRunValidator,
        IWorkflowRunReader runReader,
        IRunTimelineService timelineService,
        IWorkflowRunCanceller canceller,
        IWorkflowRunRerunner rerunner,
        CallerProjectAccess projectAccess,
        IRunListStore runStore,
        IWorkflowProjectReader workflowProjects)
    {
        _projectAccess = projectAccess;
        _runStore = runStore;
        _workflowProjects = workflowProjects;
        _runService = runService;
        _startRunValidator = startRunValidator;
        _runReader = runReader;
        _timelineService = timelineService;
        _canceller = canceller;
        _rerunner = rerunner;
    }

    /// <summary>
    /// Starts a new run of a workflow's promoted version.
    /// </summary>
    /// <param name="request">Workflow id and input payload. Validated by <c>StartRunHttpRequestValidator</c> before reaching this action.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting for the run to be accepted.</param>
    /// <returns>202 Accepted with the new run's id, or a mapped error status.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the wire-level StartRunHttpRequest with StartRunHttpRequestValidator; on an invalid body
    ///    copy the errors into ModelState and return ValidationProblem (400) without touching the service.
    /// 2. Resolve the tenant server-side from AgentPlatform.MultiTenancy's ambient
    ///    ITenantContextAccessor.Current (populated by TenantResolutionMiddleware from the
    ///    validated tenant_id claim) - NEVER from the request body, per OWASP A01 - and parse the
    ///    workflow id from the already-validated body.
    /// 3. Resolve the starter from the validated user principal (ResolveCallerUserId), never from a body field.
    ///    The caller is a user principal holding runs.start (the CanStartRun policy); trigger-fired runs do NOT
    ///    come through here, the trigger scheduler starts them in process as the trigger-scheduler service account.
    /// 4. Fail closed: when there is no validated user id, return 403 (Forbid), because project membership
    ///    cannot be checked without one.
    /// 5. Look up the workflow's project (IWorkflowProjectReader.FindAsync). When the workflow exists but the caller
    ///    is neither a project member nor a tenant Admin (CallerProjectAccess.CanAccessAsync), throw
    ///    WorkflowNotPromotedException so a hidden workflow gets the same 404 as a missing one.
    /// 6. Map the request into Application's StartRunRequest (workflow id, input payload, StartedByUserId) and
    ///    call IWorkflowRunService.StartRunAsync.
    /// 7. Map WorkflowNotPromotedException to 404 and RunQuotaExceededException to 429 - never a
    ///    generic 500 for an expected business outcome.
    /// 8. On success return 202 Accepted with a Location header pointing at the new run's status endpoint -
    ///    dispatch is fire-and-forget from the caller's perspective.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.RunStarted)]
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
            // Attribution: the starter is the validated user principal, never a body field.
            var startedByUserId = ResolveCallerUserId();

            // Fail closed: a start without a validated user cannot be checked for project membership, so it is refused.
            // (Machine callers start runs through the in-process trigger path, never this endpoint.)
            if (startedByUserId is null)
            {
                return Forbid();
            }

            // Project membership: the person must be a member of the workflow's project or a tenant Admin.
            // A hidden workflow gets the exact response a missing one gets.
            var lookup = await _workflowProjects.FindAsync(tenantId.Value, workflowId.Value, cancellationToken).ConfigureAwait(false);
            HttpContext.AuditFacts().Set("workflowId", request.WorkflowId).Set("projectId", lookup.ProjectId);
            if (lookup.Exists && !await _projectAccess.CanAccessAsync(lookup.ProjectId, cancellationToken).ConfigureAwait(false))
            {
                // build-platform-audit (T2): recorded as PROJECT_NOT_ACCESSIBLE while the answer stays the same 404 as a missing workflow.
                HttpContext.AuditFacts().Deny(AgentPlatform.Audit.Application.AuditReasonCodes.ProjectNotAccessible);
                var served = HttpContext.RequestServices.GetRequiredService<AgentPlatform.WebApiGateway.Domain.ValueObjects.EnvironmentName>();
                throw new WorkflowNotPromotedException(workflowId.ToString(), served.ToString());
            }

            var runId = await _runService
                .StartRunAsync(new StartRunRequest(workflowId, request.InputPayloadJson, StartedByUserId: startedByUserId), tenantId)
                .ConfigureAwait(false);

            HttpContext.AuditFacts().Set("runId", runId.ToString());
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
    /// Lists the ambient tenant's runs, newest-first. Every filter is applied server-side; see
    /// IWorkflowRunReader.ListAsync's remarks for how the statuses stay fresh at a bounded cost.
    /// </summary>
    /// <param name="cursor">Opaque offset cursor from a previous page's response, or absent for the first page.</param>
    /// <param name="pageSize">Rows per page, clamped to [1, 200].</param>
    /// <param name="projectId">Optional project filter.</param>
    /// <param name="status">Optional status filter: Queued, Dispatched, Running, Paused, Retrying, Completed, Failed or Cancelled.</param>
    /// <param name="workflowId">Optional workflow filter.</param>
    /// <param name="from">Optional start of the window (ISO 8601, inclusive).</param>
    /// <param name="to">Optional end of the window (ISO 8601, exclusive).</param>
    /// <param name="startedByKind">Optional origin filter: Person, Queue, Email, Schedule or Webhook (build-run-origin).</param>
    /// <returns>200 with a page and <c>nextCursor</c>; 400 for an unknown status or an inverted window.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> ListRuns(
        [FromQuery] string? cursor,
        [FromQuery] int pageSize = 50,
        [FromQuery] Guid? projectId = null,
        [FromQuery] string? status = null,
        [FromQuery] Guid? workflowId = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] string? startedByKind = null)
    {
        var tenantId = ResolveTenantId();
        var clampedPageSize = Math.Clamp(pageSize, 1, 200);
        var offset = int.TryParse(cursor, out var parsedOffset) && parsedOffset >= 0 ? parsedOffset : 0;

        Domain.Enums.RunStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<Domain.Enums.RunStatus>(status, ignoreCase: true, out var parsedStatus) || !Enum.IsDefined(parsedStatus))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The status filter is not a run status.");
            }

            statusFilter = parsedStatus;
        }

        string? kindFilter = null;
        if (!string.IsNullOrWhiteSpace(startedByKind))
        {
            if (!RunOrigin.TryParseKind(startedByKind, out var parsedKind))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The startedByKind filter must be Person, Queue, Email, Schedule or Webhook.");
            }

            kindFilter = parsedKind;
        }

        if (from is { } f && to is { } t && f >= t)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "'from' must be earlier than 'to'.");
        }

        // Project membership: filtered in the query; a project filter the caller cannot reach yields an empty page, like an unknown project.
        var filter = new RunListFilter(projectId, statusFilter, workflowId, from?.ToUniversalTime(), to?.ToUniversalTime(),
            await _projectAccess.GetListFilterAsync(HttpContext.RequestAborted).ConfigureAwait(false), kindFilter);
        var runs = await _runReader.ListAsync(tenantId, filter, clampedPageSize, offset).ConfigureAwait(false);
        var nextCursor = runs.Count == clampedPageSize ? (offset + clampedPageSize).ToString() : null;

        return Ok(new RunSummaryPageHttpResponse(runs.Select(ToHttpResponse).ToList(), nextCursor));
    }

    /// <summary>
    /// Asks the Runner to cancel a run (section 22). The run ends cooperatively: an in-flight step
    /// finishes, cleanup runs, and the run ends Cancelled. Idempotent through the Idempotency-Key header.
    /// </summary>
    /// <param name="runId">The run to cancel.</param>
    /// <param name="request">Optional reason (at most 500 characters).</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>202 when the request is recorded (the body carries the run's status now and the cancellation-requested fact); 404 for a missing or other-tenant run; 409 for a run that already finished.</returns>
    [Audited(GatewayAuditEventTypes.RunCancelled)]
    [HttpPost("{runId}/cancel")]
    [Authorize(Policy = AuthorizationPolicyNames.CanCancelRun)]
    [ServiceFilter(typeof(IdempotencyKeyActionFilter))]
    public async Task<IActionResult> CancelRun(string runId, [FromBody] CancelRunHttpRequest? request, CancellationToken cancellationToken)
    {
        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Run '{runId}' was not found.");
        }

        if (request?.Reason is { Length: > 500 })
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The reason must be at most 500 characters.");
        }

        if (!UserId.TryParse(User.FindFirst("sub")?.Value, out var requestedBy))
        {
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "The token carries no valid subject.");
        }

        var tenantId = ResolveTenantId();
        try
        {
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            await _canceller.RequestCancelAsync(parsedRunId, tenantId, requestedBy, request?.Reason, cancellationToken).ConfigureAwait(false);
            var summary = await _runReader.GetAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            return Accepted($"/api/v1/runs/{parsedRunId}", new CancelRunHttpResponse(
                parsedRunId.ToString(), summary.Status.ToString(), summary.Details?.CancellationRequested ?? true));
        }
        catch (RunNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (RunAlreadyTerminalException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }

    /// <summary>
    /// Starts a new run with the original run's input, on the workflow's CURRENTLY promoted version
    /// (which may differ from the version the original ran). The new run records the one it repeats.
    /// </summary>
    /// <param name="runId">The run to run again.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>202 with the new run's id; 404 for a missing or other-tenant run; 409 when the workflow has no promoted version or the run kept no input; 429 over quota.</returns>
    [Audited(GatewayAuditEventTypes.RunRerun)]
    [HttpPost("{runId}/rerun")]
    [Authorize(Policy = AuthorizationPolicyNames.CanRerunRun)]
    [ServiceFilter(typeof(IdempotencyKeyActionFilter))]
    public async Task<IActionResult> Rerun(string runId, CancellationToken cancellationToken)
    {
        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Run '{runId}' was not found.");
        }

        try
        {
            await EnsureRunVisibleAsync(parsedRunId, ResolveTenantId(), cancellationToken).ConfigureAwait(false);
            var newRunId = await _rerunner.RerunAsync(parsedRunId, ResolveTenantId(), cancellationToken, ResolveCallerUserId()).ConfigureAwait(false);
            HttpContext.AuditFacts().Set("newRunId", newRunId.ToString());
            return Accepted($"/api/v1/runs/{newRunId}", new StartRunHttpResponse(newRunId.ToString()));
        }
        catch (RunNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (WorkflowNotPromotedException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (RunRerunWorkflowDeletedException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (RunRerunSourceUnavailableException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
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
            await EnsureRunVisibleAsync(parsedRunId, tenantId, HttpContext.RequestAborted).ConfigureAwait(false);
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
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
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
                timeline.HistoryAvailable,
                timeline.Details?.WorkflowId,
                timeline.Details?.WorkflowName,
                timeline.Details?.WorkflowVersionNumber,
                timeline.Details?.ProjectId,
                timeline.Details?.ProjectName,
                timeline.Details?.TriggerType,
                timeline.Details?.RerunOfRunId,
                timeline.Details?.CancellationRequested ?? false,
                timeline.Details?.CancellationRequestedAt,
                timeline.Details?.InputPayloadJson,
                timeline.Failure?.StepId,
                timeline.Failure?.StepName,
                timeline.Failure?.Reason));
        }
        catch (RunNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>
    /// Added 2026-11-11 (build-run-step-details): one step's own input, output, attempts and LLM usage,
    /// fetched when a person opens the step in the run visualizer. Not part of the polled timeline.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The graph node id of the step.</param>
    /// <param name="stepDetails">The step details service (resolved per request; only this action needs it).</param>
    /// <param name="cancellationToken">Signaled if the caller goes away.</param>
    /// <param name="visit">Which visit of the node, 1 for the first (a loop or for-each runs a node more than once). Defaults to 1.</param>
    /// <returns>200 with the details, or 404 for an unknown run, another tenant's run, or a node or visit the run does not have (all identical).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Authorize with CanReadRun (runs.view), exactly like the timeline.
    /// 2. Resolve the tenant from validated claims, never from the request.
    /// 3. Build the details; an unknown run (or another tenant's), an unparseable run id, and an unknown node or visit all
    ///    return the SAME 404 body, so the response never reveals whether a run exists in another tenant.
    /// </remarks>
    [HttpGet("{runId}/steps/{nodeId}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetStepDetails(
        string runId,
        string nodeId,
        [FromServices] IRunStepDetailsService stepDetails,
        CancellationToken cancellationToken,
        [FromQuery] int visit = 1)
    {
        var tenantId = ResolveTenantId();

        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return StepNotFound();
        }

        try
        {
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            var details = await stepDetails.GetStepDetailsAsync(parsedRunId, tenantId, nodeId, visit, cancellationToken).ConfigureAwait(false);
            if (details is null)
            {
                return StepNotFound();
            }

            return Ok(new RunStepDetailsHttpResponse(
                details.RunId,
                details.NodeId,
                details.Visit,
                details.NodeType,
                details.State,
                details.StartedAt,
                details.CompletedAt,
                details.Input,
                details.InputTruncated,
                details.InputWithheld,
                details.Output,
                details.OutputTruncated,
                details.OutputWithheld,
                details.Attempts.Select(a => new RunStepAttemptHttpResponse(
                    a.Attempt, a.MaxAttempts, a.StartedAt, a.CompletedAt, a.Outcome, a.ErrorCategory, a.ErrorMessage)).ToList(),
                details.UsageRecorded,
                details.Usage is null
                    ? null
                    : new RunStepUsageHttpResponse(
                        details.Usage.Calls.Select(c => new RunStepUsageCallHttpResponse(
                            c.Provider, c.Model, c.PromptTokens, c.CompletionTokens, c.CostUsd, c.RecordedAt,
                            c.CacheReadTokens, c.CacheWriteTokens)).ToList(),
                        details.Usage.CallCount,
                        details.Usage.TotalPromptTokens,
                        details.Usage.TotalCompletionTokens,
                        details.Usage.TotalCostUsd),
                details.WithheldProperties));
        }
        catch (RunNotFoundException)
        {
            return StepNotFound();
        }
    }

    /// <summary>
    /// build-run-readability (phase A): one page of the run's steps as structured records, with the run's issues and header
    /// totals. Cheap enough to poll every few seconds while <c>isTerminal</c> is false.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="steps">The steps service (resolved per request).</param>
    /// <param name="cancellationToken">Signaled if the caller goes away.</param>
    /// <param name="page">1-based page, default 1.</param>
    /// <param name="pageSize">1 to 100, default 25.</param>
    /// <param name="outcome">all (default) or problems.</param>
    /// <param name="kind">Agent, Tool, Rule, Decision, Transform, Approval or Other.</param>
    /// <param name="q">Text search over cleaned fields, at most 100 characters.</param>
    /// <returns>200 with the page; 400 for a bad page, pageSize, outcome, kind or q; 404 (identical) for an unparseable, missing, other-tenant or unreachable run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Authorize with CanReadRun; resolve the tenant from validated claims.
    /// 2. Validate the query (400 on a bad value; nothing about the run is read yet).
    /// 3. An unparseable run id, then the project-membership gate (EnsureRunVisibleAsync), then the service; RunNotFoundException is the same 404.
    /// </remarks>
    [HttpGet("{runId}/steps")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetSteps(
        string runId,
        [FromServices] IRunStepsService steps,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? outcome = null,
        [FromQuery] string? kind = null,
        [FromQuery] string? q = null)
    {
        var tenantId = ResolveTenantId();

        if (page < 1 || pageSize < 1 || pageSize > 100)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "page must be 1 or more and pageSize between 1 and 100.");
        }

        var problemsOnly = false;
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            if (string.Equals(outcome, "problems", StringComparison.OrdinalIgnoreCase))
            {
                problemsOnly = true;
            }
            else if (!string.Equals(outcome, "all", StringComparison.OrdinalIgnoreCase))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "outcome must be all or problems.");
            }
        }

        string? kindFilter = null;
        if (!string.IsNullOrWhiteSpace(kind))
        {
            kindFilter = RunStepsService.KindNames.FirstOrDefault(k => string.Equals(k, kind, StringComparison.OrdinalIgnoreCase));
            if (kindFilter is null)
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "kind must be one of " + string.Join(", ", RunStepsService.KindNames) + ".");
            }
        }

        if (q is { Length: > 100 })
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "q must be at most 100 characters.");
        }

        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return StepNotFound();
        }

        try
        {
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            var result = await steps.GetStepsAsync(parsedRunId, tenantId, new RunStepsQuery(page, pageSize, problemsOnly, kindFilter, q), cancellationToken).ConfigureAwait(false);
            return Ok(RunReadabilityMapper.ToHttp(result));
        }
        catch (RunNotFoundException)
        {
            return StepNotFound();
        }
    }

    /// <summary>
    /// build-run-readability (phase A): a step's full cleaned input or output for "Show full" (masked, redacted, URL query strings removed, NOT cut).
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="steps">The steps service (resolved per request).</param>
    /// <param name="part">input or output; any other value gets the same 404 as an unknown step (no oracle).</param>
    /// <param name="cancellationToken">Signaled if the caller goes away.</param>
    /// <param name="visit">Which visit, default 1.</param>
    /// <returns>200 with <c>{ text, withheld }</c>; 404 (identical to every other unknown case) otherwise.</returns>
    [HttpGet("{runId}/steps/{nodeId}/payload")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetStepPayload(
        string runId,
        string nodeId,
        [FromServices] IRunStepsService steps,
        [FromQuery] string? part,
        CancellationToken cancellationToken,
        [FromQuery] int visit = 1)
    {
        var tenantId = ResolveTenantId();
        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return StepNotFound();
        }

        try
        {
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            var payload = await steps.GetStepPayloadAsync(parsedRunId, tenantId, nodeId, visit, part ?? string.Empty, cancellationToken).ConfigureAwait(false);
            return payload is null ? StepNotFound() : Ok(RunReadabilityMapper.ToHttp(payload));
        }
        catch (RunNotFoundException)
        {
            return StepNotFound();
        }
    }

    /// <summary>
    /// build-run-readability (phase A): an agent tool call's full cleaned arguments or result for "Show full". The text is as the Runner recorded it
    /// (it cuts each at 2,000 characters when recording), so this route cannot return more than that; it is cleaned and not cut again.
    /// </summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The graph node id of the agent step.</param>
    /// <param name="index">The call's 0-based recorded index (the <c>index</c> the steps route reports).</param>
    /// <param name="steps">The steps service (resolved per request).</param>
    /// <param name="part">arguments or result; any other value gets the same 404 as an unknown call.</param>
    /// <param name="cancellationToken">Signaled if the caller goes away.</param>
    /// <param name="visit">Which visit, default 1.</param>
    /// <returns>200 with <c>{ text, withheld }</c>; 404 (identical to every other unknown case) otherwise.</returns>
    [HttpGet("{runId}/steps/{nodeId}/tool-calls/{index:int}/payload")]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> GetToolCallPayload(
        string runId,
        string nodeId,
        int index,
        [FromServices] IRunStepsService steps,
        [FromQuery] string? part,
        CancellationToken cancellationToken,
        [FromQuery] int visit = 1)
    {
        var tenantId = ResolveTenantId();
        if (!RunId.TryParse(runId, out var parsedRunId))
        {
            return StepNotFound();
        }

        try
        {
            await EnsureRunVisibleAsync(parsedRunId, tenantId, cancellationToken).ConfigureAwait(false);
            var payload = await steps.GetToolCallPayloadAsync(parsedRunId, tenantId, nodeId, visit, index, part ?? string.Empty, cancellationToken).ConfigureAwait(false);
            return payload is null ? StepNotFound() : Ok(RunReadabilityMapper.ToHttp(payload));
        }
        catch (RunNotFoundException)
        {
            return StepNotFound();
        }
    }

    /// <summary>The one 404 every unknown-step case returns, with fixed text, so another tenant's run, a missing run and a missing step cannot be told apart.</summary>
    /// <summary>
    /// Project membership gate for every single-run route. Steps: (1) read the run's project with one cheap tenant-filtered
    /// query; (2) a missing run falls through so the normal path reports it; (3) a run in a project the caller is not a member
    /// of (and is not a tenant Admin for) throws the same RunNotFoundException a missing run produces, so the response is identical.
    /// A run of a workflow with no project stays reachable (unchanged behaviour).
    /// </summary>
    /// <param name="runId">The run being addressed.</param>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task EnsureRunVisibleAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken)
    {
        var details = await _runStore.GetDetailsAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (details is not null && !await _projectAccess.CanAccessAsync(details.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            throw new RunNotFoundException(runId.ToString());
        }
    }

    /// <summary>The one 404 answer of the step-detail route, used alike for a missing run, a run the caller cannot reach and a missing step (no
    /// existence leak).</summary>
    /// <returns>The 404 problem result.</returns>
    private ObjectResult StepNotFound() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "The step was not found.");

    /// <summary>Reads the caller's user id from the validated sub claim (never a body field).</summary>
    /// <returns>The id, or null when the claim is missing or not a GUID.</returns>
    private Guid? ResolveCallerUserId()
    {
        var sub = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(sub, out var userId) && userId != Guid.Empty ? userId : null;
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
        summary.OutputPayloadJson,
        summary.Details?.WorkflowId,
        summary.Details?.WorkflowName,
        summary.Details?.WorkflowVersionNumber,
        summary.Details?.ProjectId,
        summary.Details?.ProjectName,
        summary.Details?.TriggerType,
        summary.Details?.RerunOfRunId,
        summary.Details?.CancellationRequested ?? false,
        summary.Details?.CancellationRequestedAt,
        summary.Details?.InputPayloadJson,
        summary.Details?.WorkflowDeleted ?? false,
        summary.OutputWithheld,
        summary.InputWithheld,
        summary.Failure?.StepId,
        summary.Failure?.StepName,
        summary.Failure?.Reason,
        summary.Details?.StartedBy is { } origin ? new RunStartedByHttp(origin.Kind, origin.Label, origin.IsRerun) : null,
        summary.Details?.RanOn is { } ran ? new RunHostHttp(ran.MachineName, ran.RunnerId, ran.RunAs) : null,
        summary.Details?.ResumedOn is { } res ? new RunResumedHostHttp(res.MachineName, res.RunnerId, res.RunAs, res.After) : null);
}
