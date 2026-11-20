// File: WorkflowStudioChatSessionsController.cs
// Permissions: creating, sharing and unsharing a session need workflows.author; listing and reading need workflows.view.
// HTTP entry point for persisted Workflow Studio chat sessions - backs the user's own explicit
// request: "store all conversations/sessions, per user, per project, to resume and make edits
// later, can be shared to different team members." A bounded, additive feature on top of the
// already-Approved, already-shipped WorkflowStudioChatController.cs; this controller owns only
// session CRUD/sharing, never the LLM-calling logic itself (see that controller's own Chat action
// for how SessionId wires the two together).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for creating, listing, loading, and sharing persisted Workflow Studio chat sessions.</summary>
[ApiController]
[Route("api/v1/workflow-studio/sessions")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class WorkflowStudioChatSessionsController : ControllerBase
{
    private readonly IChatSessionStore _store;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectReader _projects;
    private readonly IWorkflowProjectReader _workflowProjects;

    /// <summary>Creates the controller.</summary>
    /// <param name="store">The real session store this controller's actions delegate authorization and persistence to.</param>
    /// <param name="tenantContext">The ambient, claims-populated tenant accessor.</param>
    /// <param name="projectAccess">Per-request project membership.</param>
    /// <param name="projects">Validates a supplied project id belongs to the tenant.</param>
    /// <param name="workflowProjects">Resolves the project of a supplied workflow id.</param>
    public WorkflowStudioChatSessionsController(IChatSessionStore store, ITenantContextAccessor tenantContext, CallerProjectAccess projectAccess, IProjectReader projects, IWorkflowProjectReader workflowProjects)
    {
        _store = store;
        _tenantContext = tenantContext;
        _projectAccess = projectAccess;
        _projects = projects;
        _workflowProjects = workflowProjects;
    }

    /// <summary>Creates a new chat session, owned by the calling user.</summary>
    /// <param name="request">The optional project/workflow scope and the session's title.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>201 with the new session's id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A workflow-scoped session takes its project from the WORKFLOW (looked up server-side in the validated tenant).
    ///    Any <c>ProjectId</c> in the request body is IGNORED when a workflow is supplied, so a forged or conflicting
    ///    project id can never attribute the session to a project the workflow does not belong to. (Decision: ignore,
    ///    not 400, because <c>ProjectId</c> is a legitimate field for sessions that have no workflow.)
    /// 2. A workflow that is missing, foreign-tenant or in a project the caller cannot reach is the same 404.
    /// 3. A session with no workflow is project-scoped: the supplied project must exist in the tenant and be reachable
    ///    through the project access policy (a missing, foreign or hidden project is the same 404).
    /// 4. Persist with the derived project; tenant and owner come from the validated token.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.ChatSessionCreated)]
    [HttpPost("")]
    [Authorize(Policy = AuthorizationPolicyNames.CanAuthorWorkflow)]
    public async Task<IActionResult> Create([FromBody] CreateChatSessionHttpRequest request, CancellationToken ct)
    {
        // The session's project comes from the workflow, never from the request body, when a workflow is supplied.
        Guid? sessionProjectId = request.ProjectId;
        if (request.WorkflowId is { } createWorkflow)
        {
            var lookup = await _workflowProjects.FindAsync(ResolveTenantId(), createWorkflow, ct).ConfigureAwait(false);
            if (!lookup.Exists || !await _projectAccess.CanAccessAsync(lookup.ProjectId, ct).ConfigureAwait(false))
            {
                return Problem(statusCode: StatusCodes.Status404NotFound, title: $"Workflow '{createWorkflow}' was not found.");
            }

            sessionProjectId = lookup.ProjectId;
        }
        else if (request.ProjectId is { } createProject
            && (await _projects.FindAsync(createProject).ConfigureAwait(false) is null
                || !await _projectAccess.CanAccessAsync(createProject, ct).ConfigureAwait(false)))
        {
            // Project membership: a project-scoped session may only be created in a project the caller can reach.
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The specified project was not found.");
        }

        var sessionId = await _store.CreateSessionAsync(
            ResolveTenantId(), ResolveUserId(), sessionProjectId, request.WorkflowId, request.Title, ct).ConfigureAwait(false);

        return Created($"api/v1/workflow-studio/sessions/{sessionId}", new CreateChatSessionHttpResponse(sessionId));
    }

    /// <summary>Lists every session the calling user owns or has been shared, newest-active-first.</summary>
    /// <param name="projectId">If supplied, restricts the list to sessions scoped to this project only.</param>
    /// <param name="workflowId">If supplied, restricts the list to sessions scoped to this workflow only.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [HttpGet("")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public async Task<IActionResult> List([FromQuery] Guid? projectId, [FromQuery] Guid? workflowId, CancellationToken ct)
    {
        var sessions = await _store.ListSessionsAsync(
            ResolveTenantId(), ResolveUserId(), projectId, ct, workflowId, await _projectAccess.GetListFilterAsync(ct).ConfigureAwait(false)).ConfigureAwait(false);
        return Ok(sessions);
    }

    /// <summary>Loads one session's full detail, including every message.</summary>
    /// <param name="sessionId">The session to load.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>200 with the session detail, or 404 if it does not exist for this tenant or the caller may not see it - see <see cref="IChatSessionStore.GetSessionAsync"/>'s own doc comment for why those two cases are indistinguishable on purpose.</returns>
    [HttpGet("{sessionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public async Task<IActionResult> Get(Guid sessionId, CancellationToken ct)
    {
        var detail = await _store.GetSessionAsync(sessionId, ResolveTenantId(), ResolveUserId(), ct).ConfigureAwait(false);
        if (detail is not null && !await _projectAccess.CanAccessAsync(detail.ProjectId, ct).ConfigureAwait(false))
        {
            detail = null;
        }

        return detail is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: $"Chat session '{sessionId}' was not found.")
            : Ok(detail);
    }

    /// <summary>Shares a session with another team member. Owner-only.</summary>
    /// <param name="sessionId">The session to share.</param>
    /// <param name="request">The user to grant access to.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>204 on success, 404 if the session does not exist for this tenant, 403 if the caller is not the session's owner.</returns>
    [Audited(GatewayAuditEventTypes.ChatSessionShared)]
    [HttpPost("{sessionId:guid}/share")]
    [Authorize(Policy = AuthorizationPolicyNames.CanAuthorWorkflow)]
    public async Task<IActionResult> Share(Guid sessionId, [FromBody] ShareChatSessionHttpRequest request, CancellationToken ct)
    {
        try
        {
            await EnsureSessionProjectVisibleAsync(sessionId, ct).ConfigureAwait(false);
            await _store.ShareSessionAsync(sessionId, ResolveTenantId(), ResolveUserId(), request.UserId, ct).ConfigureAwait(false);
            return NoContent();
        }
        catch (ChatSessionNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ChatSessionShareNotAuthorizedException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    /// <summary>Revokes a previously granted share. Owner-only.</summary>
    /// <param name="sessionId">The session to revoke access to.</param>
    /// <param name="userId">The user whose access is being revoked.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>204 on success, 404 if the session does not exist for this tenant, 403 if the caller is not the session's owner.</returns>
    [Audited(GatewayAuditEventTypes.ChatSessionShareRevoked)]
    [HttpDelete("{sessionId:guid}/share/{userId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanAuthorWorkflow)]
    public async Task<IActionResult> RevokeShare(Guid sessionId, Guid userId, CancellationToken ct)
    {
        try
        {
            await EnsureSessionProjectVisibleAsync(sessionId, ct).ConfigureAwait(false);
            await _store.RevokeShareAsync(sessionId, ResolveTenantId(), ResolveUserId(), userId, ct).ConfigureAwait(false);
            return NoContent();
        }
        catch (ChatSessionNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ChatSessionShareNotAuthorizedException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
    }

    /// <summary>Resolves the calling tenant from the ambient, claims-populated Multi-Tenancy accessor - the same pattern ApprovalsController.ResolveTenantId already establishes.</summary>
    /// <summary>Project membership gate for session routes that mutate: a session in a project the caller cannot reach throws the same ChatSessionNotFoundException a missing session does.</summary>
    /// <param name="sessionId">The session being changed.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task EnsureSessionProjectVisibleAsync(Guid sessionId, CancellationToken ct)
    {
        var existing = await _store.GetSessionAsync(sessionId, ResolveTenantId(), ResolveUserId(), ct).ConfigureAwait(false);
        if (existing is not null && !await _projectAccess.CanAccessAsync(existing.ProjectId, ct).ConfigureAwait(false))
        {
            throw new ChatSessionNotFoundException(sessionId);
        }
    }

    private Guid ResolveTenantId() => _tenantContext.Current.Value;

    /// <summary>Resolves the calling user from the validated "sub" claim - never from the request body, exactly as ApprovalsController.ResolveUserId already establishes.</summary>
    /// <exception cref="InvalidOperationException">Thrown if the "sub" claim is missing or malformed on an otherwise-authenticated request - a configuration/token-issuance defect, not a normal caller error, since [Authorize] already guarantees an authenticated principal reached here.</exception>
    private Guid ResolveUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(subClaim, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
