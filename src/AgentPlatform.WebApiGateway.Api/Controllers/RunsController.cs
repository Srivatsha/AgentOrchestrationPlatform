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
    /// <summary>Added 2026-11-04 (section 22): asks the Runner to end a run cooperatively.</summary>
    private readonly IWorkflowRunCanceller _canceller;
    /// <summary>Added 2026-11-04 (section 22): starts a new run from an earlier one.</summary>
    private readonly IWorkflowRunRerunner _rerunner;
    /// <summary>Resource-based check that confines a trigger caller to its own workflow on run start.</summary>
    private readonly IAuthorizationService _authorization;
    /// <summary>Per-request project membership (build-admin-users): a run is reachable only through a project the caller is a member of, or as a tenant Admin.</summary>
    private readonly CallerProjectAccess _projectAccess;
    /// <summary>Cheap run-to-project lookup used to gate single-run routes before any run data is read.</summary>
    private readonly IRunListStore _runStore;
    /// <summary>Resolves the project of the workflow being started.</summary>
    private readonly IWorkflowProjectReader _workflowProjects;
    /// <summary>Tells a trigger caller (whose sub is a trigger id) from a user, so only a user is recorded as a run's starter.</summary>
    private readonly ITriggerCallerVerifier? _triggerVerifier;

    /// <summary>Creates the controller over the application-layer run service and its request validator.</summary>
    /// <param name="runService">Holds the actual orchestration-triggering logic; this controller never bypasses it.</param>
    /// <param name="startRunValidator">Rejects a malformed <see cref="StartRunHttpRequest"/> before it reaches <paramref name="runService"/> (OWASP A03/input validation).</param>
    /// <param name="runReader">Read-only access used only by <see cref="ListRuns"/>.</param>
    /// <param name="timelineService">Builds the per-node timeline served by <see cref="GetTimeline"/>.</param>
    /// <param name="canceller">Requests cooperative cancellation (section 22).</param>
    /// <param name="rerunner">Starts a run again from an earlier one (section 22).</param>
    /// <param name="authorization">Evaluates <see cref="StartWorkflowRequirement"/> against the requested workflow.</param>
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
        IAuthorizationService authorization,
        CallerProjectAccess projectAccess,
        IRunListStore runStore,
        IWorkflowProjectReader workflowProjects,
        ITriggerCallerVerifier? triggerVerifier = null)
    {
        _projectAccess = projectAccess;
        _runStore = runStore;
        _workflowProjects = workflowProjects;
        _triggerVerifier = triggerVerifier;
        _authorization = authorization;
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
    /// 1. Resolve the tenant server-side from AgentPlatform.MultiTenancy's ambient
    ///    ITenantContextAccessor.Current (populated by TenantResolutionMiddleware from the
    ///    validated tenant_id claim) - NEVER from the request body, per OWASP A01 and this
    ///    chunk's own Definition of Done.
    /// 1b. Evaluate StartWorkflowRequirement for the requested workflow: a persona with runs.start
    ///    passes; a trigger caller passes only for its own trigger's workflow; anything else is 403.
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

        var startCheck = await _authorization
            .AuthorizeAsync(User, Guid.Parse(request.WorkflowId), new StartWorkflowRequirement())
            .ConfigureAwait(false);
        if (!startCheck.Succeeded)
        {
            return Forbid();
        }

        try
        {
            // Attribution: the starter is the validated sub claim, never a body field. A trigger caller presents
            // the trigger id as its sub: that run records TriggerId and no user.
            var (startedByUserId, triggerId) = await ResolveStarterAsync(tenantId, cancellationToken).ConfigureAwait(false);

            // Project membership: a person (not a trigger, whose identity was already checked against this
            // workflow by StartWorkflowRequirement) must be a member of the workflow's project or a tenant Admin.
            // A hidden workflow gets the exact response a missing one gets.
            if (startedByUserId is not null)
            {
                var lookup = await _workflowProjects.FindAsync(tenantId.Value, workflowId.Value, cancellationToken).ConfigureAwait(false);
                if (lookup.Exists && !await _projectAccess.CanAccessAsync(lookup.ProjectId, cancellationToken).ConfigureAwait(false))
                {
                    var served = HttpContext.RequestServices.GetRequiredService<AgentPlatform.WebApiGateway.Domain.ValueObjects.EnvironmentName>();
                    throw new WorkflowNotPromotedException(workflowId.ToString(), served.ToString());
                }
            }

            var runId = await _runService
                .StartRunAsync(new StartRunRequest(workflowId, request.InputPayloadJson, StartedByUserId: startedByUserId, TriggerId: triggerId), tenantId)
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
        [FromQuery] DateTime? to = null)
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

        if (from is { } f && to is { } t && f >= t)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "'from' must be earlier than 'to'.");
        }

        // Project membership: filtered in the query; a project filter the caller cannot reach yields an empty page, like an unknown project.
        var filter = new RunListFilter(projectId, statusFilter, workflowId, from?.ToUniversalTime(), to?.ToUniversalTime(),
            await _projectAccess.GetListFilterAsync(HttpContext.RequestAborted).ConfigureAwait(false));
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
                timeline.Details?.InputPayloadJson));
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
                            c.Provider, c.Model, c.PromptTokens, c.CompletionTokens, c.CostUsd, c.RecordedAt)).ToList(),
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

    private ObjectResult StepNotFound() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "The step was not found.");

    /// <summary>Reads the caller's user id from the validated sub claim (never a body field).</summary>
    /// <returns>The id, or null when the claim is missing or not a GUID.</returns>
    private Guid? ResolveCallerUserId()
    {
        var sub = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(sub, out var userId) && userId != Guid.Empty ? userId : null;
    }

    /// <summary>Decides who a started run is attributed to.</summary>
    /// <param name="tenantId">The caller's validated tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A user id for a user caller, or a trigger id (and no user) when the subject is an enabled trigger of the tenant.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the sub claim; none means no attribution.
    /// 2. If the subject is an enabled trigger of this tenant (a trigger caller presents its trigger id as sub), record
    ///    TriggerId and leave the user null: the trigger's id is not a tenancy user, so it must never reach StartedByUserId.
    /// 3. Otherwise the subject is a user: record it as the starter.
    /// </remarks>
    private async Task<(Guid? StartedByUserId, Guid? TriggerId)> ResolveStarterAsync(TenantId tenantId, CancellationToken cancellationToken)
    {
        var subject = ResolveCallerUserId();
        if (subject is null)
        {
            return (null, null);
        }

        if (_triggerVerifier is not null
            && await _triggerVerifier.IsEnabledTriggerAsync(tenantId.Value, subject.Value, null, cancellationToken).ConfigureAwait(false))
        {
            return (null, subject);
        }

        return (subject, null);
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
        summary.InputWithheld);
}
