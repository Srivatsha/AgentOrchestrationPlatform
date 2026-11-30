// File: ApprovalSummaryController.cs
// GET /api/v1/approvals/summary?projectId=&since=: the numbers behind the Approvals summary cards and tab badges for one project or all projects. User principals
// only (the class declares the user kind) with the same approvals.resolve policy as the lists, so 401 and 403 are audited by the platform pipeline like every sibling
// route. Tenant and user come from the validated token. A projectId the caller cannot reach (or that does not exist) is the same 404, never revealed. Every number is a
// COUNT (or one AVG) over the very query and filter its list uses, so a card equals what its filtered list shows. "since" is the start of the user's week as an instant
// (their local Monday 00:00 sent as UTC); the server only validates it, so the week boundary follows the user's time zone.

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The wire shape of the approvals summary.</summary>
/// <param name="Inbox">Pending tasks the caller can decide (equals the Inbox list total for the same project).</param>
/// <param name="Team">Pending tasks in the Team list (equals the Team list total).</param>
/// <param name="Links">Project link requests the caller could decide (own requests left out; zero without connectors.publish).</param>
/// <param name="Total">Inbox plus Links.</param>
/// <param name="Overdue">Inbox tasks past their SLA (equals the Inbox list filtered with sla=overdue).</param>
/// <param name="DueSoon">Inbox tasks within SLA and due in the next 24 hours (equals the Inbox list with sla=due24h).</param>
/// <param name="CompletedCount">Tasks decided since the window start that the caller may see (equals the completed list with since=...).</param>
/// <param name="AverageDecisionSeconds">Mean seconds from request to decision for those, or null when there are none.</param>
public sealed record ApprovalSummaryHttpResponse(int Inbox, int Team, int Links, int Total, int Overdue, int DueSoon, int CompletedCount, double? AverageDecisionSeconds);

/// <summary>Counts what is waiting for the calling user, and what was completed this week, optionally for one project.</summary>
[ApiController]
[Route("api/v1/approvals/summary")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ApprovalSummaryController : ControllerBase
{
    private readonly IApprovalCountReader _tasks;
    private readonly IProjectConnectionLinkService _links;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectReader _projectReader;

    /// <summary>Creates the controller.</summary>
    /// <param name="tasks">Counts the lists and the decision stats.</param>
    /// <param name="links">Counts the project link requests the caller could decide.</param>
    /// <param name="projectAccess">The one project access check (member or tenant Admin).</param>
    /// <param name="projectReader">Tells a missing project from an existing one.</param>
    public ApprovalSummaryController(IApprovalCountReader tasks, IProjectConnectionLinkService links, CallerProjectAccess projectAccess, IProjectReader projectReader)
    {
        _tasks = tasks;
        _links = links;
        _projectAccess = projectAccess;
        _projectReader = projectReader;
    }

    /// <summary>Returns the summary for the calling user.</summary>
    /// <param name="projectId">Optional project; omitted means all projects.</param>
    /// <param name="since">Required: the start of the user's week (ISO 8601 instant).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with the summary; 400 for a missing or invalid since; 403 without approvals.resolve or for a service principal; 404 for an unreachable or missing project; 503 when the Approvals service fails.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy and the principal kind are enforced before this runs.
    /// 2. Validate since; check the project is reachable (404 otherwise, identical to a missing project).
    /// 3. Count the lists, the SLA windows, the decisions since and the link requests, all with the same project filter.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanResolveApproval)]
    public async Task<IActionResult> Get([FromQuery] Guid? projectId, [FromQuery] string? since, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(since) || !ApprovalFilterParsing.TrySince(since, out var windowStart) || windowStart is null)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The since parameter must be the start of the week as a recent date and time.");
        }

        if (projectId is { } wanted
            && !(await _projectAccess.CanAccessAsync(wanted, cancellationToken).ConfigureAwait(false) && await _projectReader.FindAsync(wanted).ConfigureAwait(false) is not null))
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Project not found.");
        }

        try
        {
            var counts = await _tasks.SummaryAsync(projectId, windowStart.Value, cancellationToken).ConfigureAwait(false);
            var links = await _links.CountPendingForMeAsync(cancellationToken, projectId).ConfigureAwait(false);
            Response.Headers.CacheControl = "no-store";
            return Ok(new ApprovalSummaryHttpResponse(counts.Inbox, counts.Team, links, counts.Inbox + links, counts.Overdue, counts.DueSoon, counts.CompletedCount, counts.AverageDecisionSeconds));
        }
        catch (ApprovalNotPermittedException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ApprovalsServiceUnavailableException ex)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message);
        }
    }
}
