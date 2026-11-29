// File: ProjectConnectionLinksController.cs
// HTTP entry point of project connection links (build-project-connections A3). No business logic here: every action calls IProjectConnectionLinkService, which takes tenant and user from the
// validated principal (the client never sends either) and decides by project access (IProjectAccessPolicy), connectors.manage and connectors.publish. User principals only: the class
// declares the user kind, so a service principal is refused. Routes:
//   GET    /api/v1/connections/{connectionId}/project-links        the connection side's links (connectors.manage or connectors.publish, else 404; SE-P08 redaction in the service)
//   GET    /api/v1/projects/{projectId}/connection-links           the project side's links with connection and usedBy (project reach, else 404)
//   GET    /api/v1/projects/{projectId}/linkable-connections       connections not yet linked (project admins)
//   GET    /api/v1/connection-links/choices?connectionId=&projectId=   logins and operations for the Link screen (project admins; no projectId = tenant Admin)
//   POST   /api/v1/connection-links                                { connectionId, projectId|null, credentialAssetId|null, dataScope, operations } -> 201 { linkId, revisionId, status }
//   PUT    /api/v1/connection-links/{linkId}                       { credentialAssetId, dataScope, operations } -> 200 { linkId, revisionId, status } (a new Pending revision)
//   GET    /api/v1/connection-links/revisions/{revisionId}         the approval view (connectors.publish)
//   GET    /api/v1/connection-links/pending                        the approvals queue (connectors.publish)
//   POST   /api/v1/connection-links/revisions/{revisionId}/login-checks             -> 202 { jobId } (connectors.publish; slice L3: a write-rights check of the revision's own login; Cache-Control: no-store)
//   GET    /api/v1/connection-links/revisions/{revisionId}/login-checks/{jobId}     -> 200 { status, outcomeCode, message, checkedAt, verdict } (connectors.publish; any miss is the one 404)
//   POST   /api/v1/connection-links/revisions/{revisionId}/approve | reject   { comment? } -> 204 (connectors.publish, never the requester; approve: 409 WRITABLE_LOGIN_NOT_ALLOWED, slice L3)
//   POST   /api/v1/connection-links/revisions/{revisionId}/withdraw           -> 204 (the requester or a tenant Admin)
//   DELETE /api/v1/connection-links/{linkId}                       -> 204 (a project admin, a tenant Admin or a connectors.publish holder; no approval)
// Refusals are ProblemDetails with a plain "detail" and a stable "code" extension (LINK_TARGET_NOT_FOUND, PROJECT_ADMIN_REQUIRED, LINK_EXISTS, CHANGE_PENDING, MAKER_CHECKER, LINK_CHANGED,
// ALREADY_DECIDED, LOGIN_KIND_NOT_ACCEPTED, ...). Every write is [Audited] with Required (the Granted record is written before the change by the service); every refusal sets its code on the
// audit facts, so the pipeline writes the Denied row. The audited pipeline never reads a request body into a record: only the closed id attributes the service describes.

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Project connection links: lists, choices, request, change, approval, withdrawal and removal.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ProjectConnectionLinksController : CatalogControllerBase
{
    private readonly IProjectConnectionLinkService _service;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The link service.</param>
    public ProjectConnectionLinksController(IProjectConnectionLinkService service) => _service = service;

    /// <summary>The connection side: every link of a connection.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the rows; 404 for a caller with neither connectors.manage nor connectors.publish, and for a missing or foreign connection.</returns>
    [HttpGet("api/v1/connections/{connectionId:guid}/project-links")]
    public Task<IActionResult> ListForConnection(Guid connectionId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.ListForConnectionAsync(connectionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>The project side: the project's links with their connections and usage.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the rows; 404 for a project the caller cannot reach.</returns>
    [HttpGet("api/v1/projects/{projectId:guid}/connection-links")]
    public Task<IActionResult> ListForProject(Guid projectId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.ListForProjectAsync(projectId, cancellationToken).ConfigureAwait(false)));

    /// <summary>The connections a project may still be linked to.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the connections; 404 or 403 PROJECT_ADMIN_REQUIRED.</returns>
    [HttpGet("api/v1/projects/{projectId:guid}/linkable-connections")]
    public Task<IActionResult> ListLinkable(Guid projectId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.ListLinkableConnectionsAsync(projectId, cancellationToken).ConfigureAwait(false)));

    /// <summary>The Link screen's logins (kind rule and provenance applied) and operations.</summary>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">The project; omitted means workflows outside a project (tenant Admin only).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the choices; 404, 403 PROJECT_ADMIN_REQUIRED or 409 CONNECTION_NOT_ACTIVE.</returns>
    [HttpGet("api/v1/connection-links/choices")]
    public Task<IActionResult> Choices([FromQuery] Guid connectionId, [FromQuery] Guid? projectId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.GetChoicesAsync(connectionId, projectId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Requests a new link (a Pending first revision that a second person approves).</summary>
    /// <param name="request">The connection, project, login and data scope.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>201 { linkId, revisionId, status: WaitingForApproval }; 400, 403, 404, 409 or 429 with a code.</returns>
    [Audited(ProjectLinkAuditEventTypes.Requested, Required = true)]
    [HttpPost("api/v1/connection-links")]
    public Task<IActionResult> RequestLink([FromBody] CreateLinkHttpRequest request, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        var created = await _service.RequestAsync(
            new CreateLinkCommand(request.ConnectionId ?? Guid.Empty, request.ProjectId, request.CredentialAssetId, request.DataScope, request.Operations, request.AllowSend), cancellationToken).ConfigureAwait(false);
        return StatusCode(StatusCodes.Status201Created, created);
    });

    /// <summary>Requests a change of a link's login and/or data (a Pending revision; the approved one stays in force).</summary>
    /// <param name="linkId">The link.</param>
    /// <param name="request">The login and data after the change.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 { linkId, revisionId, status }; 400 NO_CHANGE and the request codes; 409 CHANGE_PENDING.</returns>
    [Audited(ProjectLinkAuditEventTypes.ChangeRequested, Required = true)]
    [HttpPut("api/v1/connection-links/{linkId:guid}")]
    public Task<IActionResult> Change(Guid linkId, [FromBody] ChangeLinkHttpRequest request, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.ChangeAsync(linkId, new ChangeLinkCommand(request.CredentialAssetId, request.DataScope, request.Operations, request.AllowSend), cancellationToken).ConfigureAwait(false)));

    /// <summary>The approval view of a revision.</summary>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the view; 404.</returns>
    [HttpGet("api/v1/connection-links/revisions/{revisionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> GetRevision(Guid revisionId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.GetRevisionAsync(revisionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Slice L3: asks the Runner to read the WRITE RIGHTS of a link revision's own login against the connection's approved destination (no data is read).</summary>
    /// <param name="revisionId">The link revision.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>202 { jobId }; 404 for a foreign or missing revision; 409 CONNECTION_NOT_ACTIVE, CONNECTION_ARCHIVED, NOT_RELATIONAL, LINK_LOGIN_NOT_AVAILABLE or JOB_OPEN; 429 TEST_RATE_LIMITED or LINK_LOGIN_CHECK_RATE_LIMITED; 503 when the audit record cannot be written (no job then).</returns>
    [Audited(ProjectLinkAuditEventTypes.LoginCheckRequested, Required = true)]
    [HttpPost("api/v1/connection-links/revisions/{revisionId:guid}/login-checks")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> RequestLoginCheck(Guid revisionId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        Response.Headers.CacheControl = "no-store";
        var accepted = await _service.RequestLoginCheckAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connection-links/revisions/{revisionId}/login-checks/{accepted.JobId}", accepted);
    });

    /// <summary>Slice L3: reads a login check job of a link revision: status, fixed outcome message and the job's own verdict. Never cached.</summary>
    /// <param name="revisionId">The link revision.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 { status, outcomeCode, message, checkedAt, verdict }; 404 for anything else (foreign, missing, another revision's job, another kind).</returns>
    [HttpGet("api/v1/connection-links/revisions/{revisionId:guid}/login-checks/{jobId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> GetLoginCheck(Guid revisionId, Guid jobId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await _service.GetLoginCheckAsync(revisionId, jobId, cancellationToken).ConfigureAwait(false));
    });

    /// <summary>The approvals queue: Pending revisions of the tenant, newest first.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 the entries with isOwnRequest.</returns>
    [HttpGet("api/v1/connection-links/pending")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> ListPending(CancellationToken cancellationToken) => LinkRunAsync(async () =>
        Ok(await _service.ListPendingAsync(cancellationToken).ConfigureAwait(false)));

    /// <summary>Approves a revision: connectors.publish, never the requester; re-checked inside one transaction.</summary>
    /// <param name="revisionId">The revision.</param>
    /// <param name="request">Optionally a comment (0 to 1,000 characters).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 403 MAKER_CHECKER; 409 ALREADY_DECIDED or LINK_CHANGED.</returns>
    [Audited(ProjectLinkAuditEventTypes.Approved, Required = true)]
    [HttpPost("api/v1/connection-links/revisions/{revisionId:guid}/approve")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> Approve(Guid revisionId, [FromBody] LinkDecisionHttpRequest? request, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        await _service.ApproveAsync(revisionId, request?.Comment, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Rejects a revision: connectors.publish, never the requester. Rejecting a link's first revision removes the link.</summary>
    /// <param name="revisionId">The revision.</param>
    /// <param name="request">Optionally a comment.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 403 MAKER_CHECKER; 409 ALREADY_DECIDED.</returns>
    [Audited(ProjectLinkAuditEventTypes.Rejected, Required = true)]
    [HttpPost("api/v1/connection-links/revisions/{revisionId:guid}/reject")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishConnectors)]
    public Task<IActionResult> Reject(Guid revisionId, [FromBody] LinkDecisionHttpRequest? request, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        await _service.RejectAsync(revisionId, request?.Comment, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Withdraws a Pending revision: its requester or a tenant Admin.</summary>
    /// <param name="revisionId">The revision.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 403 WITHDRAW_NOT_ALLOWED; 404; 409 ALREADY_DECIDED.</returns>
    [Audited(ProjectLinkAuditEventTypes.Withdrawn, Required = true)]
    [HttpPost("api/v1/connection-links/revisions/{revisionId:guid}/withdraw")]
    public Task<IActionResult> Withdraw(Guid revisionId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        await _service.WithdrawAsync(revisionId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Removes a link: a project admin, a tenant Admin or a connectors.publish holder; no approval (it only takes access away).</summary>
    /// <param name="linkId">The link.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>204; 403 PROJECT_ADMIN_REQUIRED; 404.</returns>
    [Audited(ProjectLinkAuditEventTypes.Removed, Required = true)]
    [HttpDelete("api/v1/connection-links/{linkId:guid}")]
    public Task<IActionResult> Remove(Guid linkId, CancellationToken cancellationToken) => LinkRunAsync(async () =>
    {
        await _service.RemoveAsync(linkId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Runs an action and maps the link service's coded refusals (and the catalog's own) to problem responses.</summary>
    /// <param name="action">The action body.</param>
    /// <returns>The action's result or the mapped problem.</returns>
    /// <remarks>Steps: run through the catalog base mapping; a coded refusal sets its code on the audit facts (so the pipeline writes the Denied row) and answers a ProblemDetails with a plain detail and the code.</remarks>
    private async Task<IActionResult> LinkRunAsync(Func<Task<IActionResult>> action) =>
        await RunAsync(async () =>
        {
            try
            {
                return await action().ConfigureAwait(false);
            }
            catch (ProjectConnectionLinkException ex)
            {
                HttpContext.AuditFacts().Deny(ex.Code);
                var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: ex.Status, title: TitleFor(ex.Status), detail: ex.Message);
                problem.Extensions["code"] = ex.Code;
                return new ObjectResult(problem) { StatusCode = ex.Status };
            }
        }).ConfigureAwait(false);

    /// <summary>The short title of a status.</summary>
    /// <param name="status">The HTTP status.</param>
    /// <returns>The title.</returns>
    private static string TitleFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "The request is invalid.",
        StatusCodes.Status403Forbidden => "You are not allowed to do that.",
        StatusCodes.Status404NotFound => "The requested item was not found.",
        StatusCodes.Status409Conflict => "The request conflicts with the current state.",
        StatusCodes.Status429TooManyRequests => "Too many requests.",
        _ => "The request could not be completed.",
    };
}

/// <summary>Wire request of POST /api/v1/connection-links.</summary>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ProjectId">The project, or null for workflows outside a project (tenant Admin only).</param>
/// <param name="CredentialAssetId">The login (a Credential asset), or null for a connection without a login.</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
/// <param name="AllowSend">build-send-email-step: also allow the project to SEND email through the connection (a mailbox connection approved for sending); omitted means false.</param>
public sealed record CreateLinkHttpRequest(Guid? ConnectionId, Guid? ProjectId, Guid? CredentialAssetId, string? DataScope, List<string?>? Operations, bool? AllowSend = null);

/// <summary>Wire request of PUT /api/v1/connection-links/{linkId}.</summary>
/// <param name="CredentialAssetId">The login after the change (the current one when only data changes).</param>
/// <param name="DataScope">all or selected.</param>
/// <param name="Operations">The operation keys of a selected scope.</param>
/// <param name="AllowSend">build-send-email-step: the send permission after the change; omitted keeps the approved revision's value.</param>
public sealed record ChangeLinkHttpRequest(Guid? CredentialAssetId, string? DataScope, List<string?>? Operations, bool? AllowSend = null);

/// <summary>Wire request of approve and reject.</summary>
/// <param name="Comment">An optional comment of 0 to 1,000 characters.</param>
public sealed record LinkDecisionHttpRequest(string? Comment);
