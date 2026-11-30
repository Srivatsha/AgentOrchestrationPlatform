// File: ApprovalCountsController.cs
// GET /api/v1/approvals/counts: the numbers on the Approvals tabs and the left-menu badge. One small read, user principals only
// (the class declares the user kind, so a service principal is refused and audited like every other user route) and the same
// approvals.resolve policy as the lists. Tenant and user come from the validated token, never from the request. Counts are COUNT
// queries over the very filters the lists use (project access through the Approvals query's scope, assignee rule, tenant), so an
// item in a project the caller cannot reach, or in another tenant, is never counted and no count reveals it exists.

using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The wire shape of the approval counts.</summary>
/// <param name="Inbox">Pending tasks the caller may decide (equals the Inbox list total).</param>
/// <param name="Team">Pending tasks in the Team list (equals the Team list total; includes tasks the caller can only read).</param>
/// <param name="Links">Project link requests the caller could decide: zero without connectors.publish, and the caller's own requests are left out.</param>
/// <param name="Total">What the left-menu badge shows: Inbox plus Links (the two things the caller can act on; Team is not added because it repeats the Inbox and holds read-only rows).</param>
public sealed record ApprovalCountsHttpResponse(int Inbox, int Team, int Links, int Total);

/// <summary>Counts what is waiting for the calling user on each approvals tab.</summary>
[ApiController]
[Route("api/v1/approvals/counts")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ApprovalCountsController : ControllerBase
{
    private readonly IApprovalCountReader _tasks;
    private readonly IProjectConnectionLinkService _links;

    /// <summary>Creates the controller.</summary>
    /// <param name="tasks">Counts the Inbox and Team lists.</param>
    /// <param name="links">Counts the project link requests the caller could decide.</param>
    public ApprovalCountsController(IApprovalCountReader tasks, IProjectConnectionLinkService links)
    {
        _tasks = tasks;
        _links = links;
    }

    /// <summary>Returns the counts for the calling user.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>200 with <c>{ inbox, team, links, total }</c>; 403 without approvals.resolve or for a service principal; 503 when the Approvals service fails.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The policy and the principal kind are enforced before this runs.
    /// 2. Count the Inbox and Team lists (same filters as the lists) and the link requests the caller could decide.
    /// 3. Total is Inbox plus Links.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanResolveApproval)]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        try
        {
            var counts = await _tasks.CountAsync(cancellationToken).ConfigureAwait(false);
            var links = await _links.CountPendingForMeAsync(cancellationToken).ConfigureAwait(false);
            Response.Headers.CacheControl = "no-store";
            return Ok(new ApprovalCountsHttpResponse(counts.Inbox, counts.Team, links, counts.Inbox + links));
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
