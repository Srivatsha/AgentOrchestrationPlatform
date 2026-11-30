// File: ApprovalsController.cs
// The HTTP surface of the approval inbox (component-technical-specification.md sections 1 and 22).
// It translates HTTP to the Gateway's own ports only: IApprovalInbox (which tasks the caller may see,
// enriched) and IApprovalTaskService (resolve, as the caller). The resolver is the validated "sub"
// claim and the caller's own token is forwarded to the Approvals API, which decides whether they may
// resolve; nothing the client sends can name a different resolver.
//
// Status mapping for resolve: 204 resolved; 409 "someone else already handled it" (a benign race, not
// a failure); 403 the caller is not an assignee; 404 no such task for the caller's tenant (identical
// for another tenant's task); 503 the Approvals service could not be reached.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Lists, reads and resolves approval tasks for the calling user.</summary>
[ApiController]
[Route("api/v1/approvals")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ApprovalsController : ControllerBase
{
    private readonly IApprovalTaskService _approvalTaskService;
    private readonly IValidator<ResolveApprovalHttpRequest> _resolveValidator;
    private readonly IApprovalInbox _inbox;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectScopeReader _projectScopes;
    private readonly IProjectReader _projectReader;

    /// <summary>Creates the controller.</summary>
    /// <param name="approvalTaskService">Resolves tasks through the Approvals service, as the caller.</param>
    /// <param name="resolveValidator">Rejects a malformed resolve request before it reaches the service.</param>
    /// <param name="inbox">Lists and reads the tasks the caller may see.</param>
    /// <param name="projectAccess">Per-request project membership: tasks of workflows in projects the caller is not a member of are hidden.</param>
    /// <param name="projectScopes">Resolves a task's project before it is resolved.</param>
    /// <param name="projectReader">Resolves project names for the project shown beside each task's workflow (required: a missing reader must fail at startup, not silently drop project names).</param>
    public ApprovalsController(IApprovalTaskService approvalTaskService, IValidator<ResolveApprovalHttpRequest> resolveValidator, IApprovalInbox inbox, CallerProjectAccess projectAccess, IProjectScopeReader projectScopes, IProjectReader projectReader)
    {
        _projectReader = projectReader ?? throw new ArgumentNullException(nameof(projectReader));
        _approvalTaskService = approvalTaskService;
        _resolveValidator = resolveValidator;
        _inbox = inbox;
        _projectAccess = projectAccess;
        _projectScopes = projectScopes;
    }

    /// <summary>Lists approval tasks the caller may see.</summary>
    /// <param name="state"><c>pending</c> (default) or <c>resolved</c> (tasks already closed: decided, or cancelled with their run).</param>
    /// <param name="scope"><c>mine</c> (default: tasks the caller may resolve) or <c>team</c> (pending only: also every pending task of a workflow in a project the caller can reach, whoever it is assigned to; the caller's own tasks stay included).</param>
    /// <param name="limit">Obsolete: accepted for old callers, ignored; use <paramref name="page"/> and <paramref name="pageSize"/>.</param>
    /// <param name="page">1-based page (default 1).</param>
    /// <param name="pageSize">Rows per page, 1 to 100 (default 25).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="projectId">Optional: only tasks of this project (404 when the caller cannot reach it).</param>
    /// <param name="sla">Optional, pending lists: <c>overdue</c> or <c>due24h</c>.</param>
    /// <param name="since">Optional, completed list: only tasks decided at or after this instant.</param>
    /// <returns>200 with <c>{ items, totalCount, page, pageSize }</c>; 400 for an unknown state or a bad filter; 404 for an unreachable project; 503 when the Approvals service is unreachable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the inbox for one page of the caller's visible tasks (project membership and the assignee rule are applied inside the Approvals query).
    /// 2. The total is the count of those visible tasks, taken in the same query; name only the page's projects.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanResolveApproval)]
    public async Task<IActionResult> List([FromQuery] string? state, [FromQuery] int limit = 50, [FromQuery] int? page = null, [FromQuery] int? pageSize = null, CancellationToken cancellationToken = default, [FromQuery] string? scope = null, [FromQuery] Guid? projectId = null, [FromQuery] string? sla = null, [FromQuery] string? since = null)
    {
        var teamScope = false;
        switch (scope?.ToLowerInvariant())
        {
            case null:
            case "":
            case "mine":
                break;
            case "team":
                teamScope = true;
                break;
            default:
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The scope filter must be 'mine' or 'team'.");
        }

        ApprovalListState listState;
        switch (state?.ToLowerInvariant())
        {
            case null:
            case "":
            case "pending":
                listState = ApprovalListState.Pending;
                break;
            case "resolved":
            case "closed":
                listState = ApprovalListState.Closed;
                break;
            default:
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The state filter must be 'pending' or 'resolved'.");
        }

        if (teamScope)
        {
            if (listState != ApprovalListState.Pending)
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The 'team' scope applies to pending approvals only.");
            }

            listState = ApprovalListState.PendingTeam;
        }

        // Optional narrowing (summary cards, owner 2026-11-29): one project, an SLA window (pending lists), a decided-since instant (completed list).
        if (!ApprovalFilterParsing.TrySla(sla, out var slaWindow) || (slaWindow != ApprovalSlaWindow.None && listState == ApprovalListState.Closed))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The sla filter must be 'overdue' or 'due24h' and applies to pending approvals only.");
        }

        if (!ApprovalFilterParsing.TrySince(since, out var decidedSince) || (decidedSince is not null && listState != ApprovalListState.Closed))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The since filter must be a recent date and time and applies to completed approvals only.");
        }

        if (projectId is { } wanted && !await ProjectIsReachableAsync(wanted, cancellationToken).ConfigureAwait(false))
        {
            // A project the caller cannot reach answers exactly as a missing one does.
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Project not found.");
        }

        var filter = projectId is null && slaWindow == ApprovalSlaWindow.None && decidedSince is null ? null : new ApprovalListFilterSpec(projectId, slaWindow, decidedSince);

        try
        {
            // The page is cut in the Approvals data query (scope and assignee rules first, then count and OFFSET/FETCH);
            // only that page is enriched. The old limit parameter is accepted but no longer bounds anything.
            _ = limit;
            var (number, size) = PagedResponse.Normalize(page, pageSize);
            var result = await _inbox.ListPageAsync(ResolveTenantId(), listState, number, size, cancellationToken,
                await _projectAccess.GetListFilterAsync(cancellationToken).ConfigureAwait(false), filter).ConfigureAwait(false);
            var names = await ResolveProjectNamesAsync(result.Items.Select(t => t.ProjectId), cancellationToken).ConfigureAwait(false);
            return Ok(PagedResponse.From(result.Items.Select(t => ToResponse(t, names)).ToList(), result.TotalCount, number, size));
        }
        catch (ApprovalsServiceUnavailableException ex)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message);
        }
    }

    /// <summary>Reads one task with its decision context: workflow, node, the run's input and the preceding node's output.</summary>
    /// <param name="taskId">The task.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with the detail; 404 when the task does not exist for this caller (identical for another tenant's task).</returns>
    [HttpGet("{taskId}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanResolveApproval)]
    public async Task<IActionResult> Get(string taskId, CancellationToken cancellationToken)
    {
        if (!ApprovalTaskId.TryParse(taskId, out var parsedTaskId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Approval task '{taskId}' was not found.");
        }

        try
        {
            var detail = await _inbox.GetAsync(ResolveTenantId(), parsedTaskId.Value, cancellationToken,
                await _projectAccess.GetListFilterAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            var names = await ResolveProjectNamesAsync(new[] { detail.Task.ProjectId }, cancellationToken).ConfigureAwait(false);
            return Ok(new ApprovalTaskDetailHttpResponse(ToResponse(detail.Task, names), detail.RunInputJson, detail.PrecedingOutputJson, detail.Truncated));
        }
        catch (ApprovalTaskNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ApprovalsServiceUnavailableException ex)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message);
        }
    }

    /// <summary>Resolves a pending task as the caller.</summary>
    /// <param name="taskId">The task.</param>
    /// <param name="request">The decision ("approved" or "rejected") and an optional comment (required when rejecting).</param>
    /// <returns>204 resolved; 400 invalid body; 403 not an assignee; 404 no such task; 409 already handled; 503 Approvals service unreachable.</returns>
    [Audited(GatewayAuditEventTypes.ApprovalResolved)]
    [HttpPost("{taskId}/resolve")]
    [Authorize(Policy = AuthorizationPolicyNames.CanResolveApproval)]
    [ServiceFilter(typeof(IdempotencyKeyActionFilter))]
    public async Task<IActionResult> Resolve(string taskId, [FromBody] ResolveApprovalHttpRequest request)
    {
        var validation = await _resolveValidator.ValidateAsync(request).ConfigureAwait(false);
        if (!validation.IsValid)
        {
            foreach (var error in validation.Errors)
            {
                ModelState.AddModelError(error.PropertyName, error.ErrorMessage);
            }

            return ValidationProblem(ModelState);
        }

        if (!ApprovalTaskId.TryParse(taskId, out var parsedTaskId))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Approval task '{taskId}' was not found.");
        }

        // Project membership: a task of a workflow in a project the caller is not a member of (and not Admin for)
        // gets exactly the response a missing task gets, before the Approvals service is called.
        var taskProject = await _projectScopes.OfApprovalTaskAsync(ResolveTenantId().Value, parsedTaskId.Value, HttpContext.RequestAborted).ConfigureAwait(false);
        if (taskProject.Exists && !await _projectAccess.CanAccessAsync(taskProject.ProjectId, HttpContext.RequestAborted).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: new ApprovalTaskNotFoundException(parsedTaskId.Value.ToString()).Message);
        }

        var resolverUserId = ResolveUserId();
        var decision = request.Decision == "approved" ? ApprovalDecision.Approved : ApprovalDecision.Rejected;
        HttpContext.AuditFacts().Set("decision", decision.ToString()); // the enum name only; the comment is never recorded (T3, T9)

        try
        {
            await _approvalTaskService.ResolveAsync(parsedTaskId, decision, resolverUserId, request.Comment).ConfigureAwait(false);
            return NoContent();
        }
        catch (TaskAlreadyResolvedException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (ApprovalNotPermittedException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ApprovalTaskNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ApprovalsServiceUnavailableException ex)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message);
        }
    }

    /// <summary>Whether a project id names a project the caller can reach (the one access policy decides; a missing project is unreachable too).</summary>
    /// <param name="projectId">The project id from the request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True when the caller may use the project as a filter.</returns>
    private async Task<bool> ProjectIsReachableAsync(Guid projectId, CancellationToken cancellationToken) =>
        await _projectAccess.CanAccessAsync(projectId, cancellationToken).ConfigureAwait(false)
        && await _projectReader.FindAsync(projectId).ConfigureAwait(false) is not null;

    /// <summary>Resolves the names of the projects the given tasks belong to, for the caller.</summary>
    /// <param name="projectIds">The tasks' project ids (nulls ignored).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Project id to name, holding only projects the caller may reach (the single access policy decides; tasks of unreachable projects are already excluded from the list).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the distinct non-null ids.
    /// 2. Keep only ids CallerProjectAccess allows, then read each through IProjectReader (ambient tenant filter).
    /// </remarks>
    private async Task<IReadOnlyDictionary<Guid, string>> ResolveProjectNamesAsync(IEnumerable<Guid?> projectIds, CancellationToken cancellationToken)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var id in projectIds.Where(p => p.HasValue).Select(p => p!.Value).Distinct())
        {
            if (!await _projectAccess.CanAccessAsync(id, cancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            var project = await _projectReader.FindAsync(id).ConfigureAwait(false);
            if (project is not null)
            {
                names[id] = project.Name;
            }
        }

        return names;
    }

    /// <summary>Maps an inbox view to the wire response, computing the overdue flag and naming the project from the caller's visible projects.</summary>
    /// <param name="t">The task view.</param>
    /// <param name="projectNames">Names of the projects the caller can see, by id.</param>
    /// <returns>The response.</returns>
    private static ApprovalTaskHttpResponse ToResponse(ApprovalTaskView t, IReadOnlyDictionary<Guid, string> projectNames) => new(
        t.TaskId.ToString(),
        t.RunId.ToString(),
        t.NodeId,
        t.NodeName,
        t.AssigneeKind,
        t.Assignee,
        t.Status,
        t.CreatedAt,
        t.SlaDeadline,
        t.Status == "Pending" && t.SlaDeadline < DateTime.UtcNow,
        t.WorkflowId,
        t.WorkflowName,
        t.WorkflowVersionNumber,
        t.ResolvedBy,
        t.ResolvedByName,
        t.Decision,
        t.Comment,
        t.ResolvedAt,
        t.ProjectId,
        t.ProjectId is { } pid && projectNames.TryGetValue(pid, out var projectName) ? projectName : null);

    /// <summary>The ambient tenant of the request (resolved from the validated token by the tenant middleware, never from a parameter).</summary>
    /// <returns>The tenant id.</returns>
    private TenantId ResolveTenantId() =>
        new(HttpContext.RequestServices
            .GetRequiredService<AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor>()
            .Current.Value);

    /// <summary>The calling user's id from the validated token's subject claim.</summary>
    /// <returns>The user id.</returns>
    /// <exception cref="InvalidOperationException">The authenticated request has no valid subject claim.</exception>
    /// <remarks>Steps: read the mapped name-identifier claim, else the raw "sub" claim; parse it as a user id; a missing or malformed subject is a
    /// programming or configuration error, not a client error, so it throws.</remarks>
    private UserId ResolveUserId()
    {
        var subClaim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return UserId.TryParse(subClaim, out var userId)
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
