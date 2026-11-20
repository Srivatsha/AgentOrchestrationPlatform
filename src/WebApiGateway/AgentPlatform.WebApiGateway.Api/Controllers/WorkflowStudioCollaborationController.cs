// File: WorkflowStudioCollaborationController.cs
// HTTP entry points for Studio's collaboration features: threaded comments, the per-workflow audit feed
// and the tenant member directory. Tenant comes from the ambient claims-populated accessor and the user
// from the validated "sub" claim - never from a request body. Existence-hiding: a workflow or comment in
// another tenant is a plain 404; a same-tenant non-author editing/deleting is 403.
//
// Permissions (build-permission-enforcement): every route needs workflows.view, comment writes included.
// Decision: reviewers (Approver, Viewer) may comment, so commenting is gated by workflows.view and not
// workflows.author; editing, deleting and resolving a comment keep their own author/owner rules in the store.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>POST body for a new comment.</summary>
/// <param name="Body">Comment text.</param>
/// <param name="NodeId">Node the thread is about, or null for the whole workflow.</param>
/// <param name="ParentCommentId">Thread root being replied to, or null.</param>
public sealed record AddWorkflowCommentHttpRequest(string? Body, string? NodeId, Guid? ParentCommentId);

/// <summary>PUT body for editing a comment.</summary>
/// <param name="Body">New text.</param>
public sealed record EditWorkflowCommentHttpRequest(string? Body);

/// <summary>PUT body for resolving/reopening a thread.</summary>
/// <param name="Resolved">True to resolve.</param>
public sealed record ResolveWorkflowCommentHttpRequest(bool Resolved);

/// <summary>Comments, audit feed and member directory for Workflow Studio.</summary>
[ApiController]
[Route("api/v1/workflow-studio")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class WorkflowStudioCollaborationController : ControllerBase
{
    private readonly IWorkflowCommentStore _comments;
    private readonly IWorkflowAuditReader _audit;
    private readonly ITenantUserDirectory _directory;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IWorkflowProjectReader _workflowProjects;
    private readonly IProjectScopeReader _projectScopes;

    /// <summary>Creates the controller.</summary>
    /// <param name="comments">Comment store.</param>
    /// <param name="audit">Audit reader.</param>
    /// <param name="directory">Member directory.</param>
    /// <param name="tenantContext">The ambient, claims-populated tenant accessor.</param>
    public WorkflowStudioCollaborationController(IWorkflowCommentStore comments, IWorkflowAuditReader audit, ITenantUserDirectory directory, ITenantContextAccessor tenantContext, CallerProjectAccess projectAccess, IWorkflowProjectReader workflowProjects, IProjectScopeReader projectScopes)
    {
        _comments = comments;
        _audit = audit;
        _directory = directory;
        _tenantContext = tenantContext;
        _projectAccess = projectAccess;
        _workflowProjects = workflowProjects;
        _projectScopes = projectScopes;
    }

    /// <summary>Lists a workflow's comments.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [HttpGet("workflows/{workflowId:guid}/comments")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> ListComments(Guid workflowId, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureWorkflowVisibleAsync(workflowId, ct).ConfigureAwait(false);
            return Ok(await _comments.ListAsync(workflowId, Tenant(), ct).ConfigureAwait(false));
        });

    /// <summary>Adds a comment or reply.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="request">The comment.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [NotAudited("Studio collaboration comment (free text); kept with its own author and history in the Studio comment trail (GET workflows/{id}/audit); no security effect.")]
    [HttpPost("workflows/{workflowId:guid}/comments")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> AddComment(Guid workflowId, [FromBody] AddWorkflowCommentHttpRequest request, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureWorkflowVisibleAsync(workflowId, ct).ConfigureAwait(false);
            return Ok(await _comments.AddAsync(workflowId, Tenant(), User_(), request.NodeId, request.ParentCommentId, request.Body ?? "", ct).ConfigureAwait(false));
        });

    /// <summary>Edits a comment (author only).</summary>
    /// <param name="commentId">The comment.</param>
    /// <param name="request">New text.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [NotAudited("Studio collaboration comment edit; kept in the Studio comment trail; no security effect.")]
    [HttpPut("comments/{commentId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> EditComment(Guid commentId, [FromBody] EditWorkflowCommentHttpRequest request, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureCommentVisibleAsync(commentId, ct).ConfigureAwait(false);
            return Ok(await _comments.EditAsync(commentId, Tenant(), User_(), request.Body ?? "", ct).ConfigureAwait(false));
        });

    /// <summary>Deletes a comment (author only).</summary>
    /// <param name="commentId">The comment.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [NotAudited("Studio collaboration comment deletion (author only); kept in the Studio comment trail; no security effect.")]
    [HttpDelete("comments/{commentId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> DeleteComment(Guid commentId, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureCommentVisibleAsync(commentId, ct).ConfigureAwait(false);
            await _comments.DeleteAsync(commentId, Tenant(), User_(), ct).ConfigureAwait(false);
            return NoContent();
        });

    /// <summary>Resolves or reopens a thread.</summary>
    /// <param name="commentId">The thread root.</param>
    /// <param name="request">Desired state.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [NotAudited("Studio collaboration comment resolution flag; kept in the Studio comment trail; no security effect.")]
    [HttpPut("comments/{commentId:guid}/resolution")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> Resolve(Guid commentId, [FromBody] ResolveWorkflowCommentHttpRequest request, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureCommentVisibleAsync(commentId, ct).ConfigureAwait(false);
            return Ok(await _comments.SetResolvedAsync(commentId, Tenant(), User_(), request.Resolved, ct).ConfigureAwait(false));
        });

    /// <summary>The "who changed what" feed.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="ct">Propagates cancellation.</param>
    [HttpGet("workflows/{workflowId:guid}/audit")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> Audit(Guid workflowId, CancellationToken ct) =>
        Run(async () =>
        {
            await EnsureWorkflowVisibleAsync(workflowId, ct).ConfigureAwait(false);
            return Ok(await _audit.ListAsync(workflowId, Tenant(), ct).ConfigureAwait(false));
        });

    /// <summary>Members of the caller's tenant (id + display name only).</summary>
    /// <param name="ct">Propagates cancellation.</param>
    [HttpGet("directory/members")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public Task<IActionResult> Members(CancellationToken ct) =>
        Run(async () => Ok(await _directory.ListMembersAsync(Tenant(), ct).ConfigureAwait(false)));

    /// <summary>Maps domain exceptions to the existence-hiding HTTP statuses described in the file header.</summary>
    private async Task<IActionResult> Run(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is StudioWorkflowNotFoundException or WorkflowCommentNotFoundException)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (WorkflowCommentForbiddenException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
    }

    /// <summary>The caller's tenant, from the validated request context rather than anything the client sent.</summary>
    /// <summary>Project membership gate: a workflow in a project the caller cannot reach throws the same StudioWorkflowNotFoundException a missing workflow does.</summary>
    /// <param name="workflowId">The workflow being addressed.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task EnsureWorkflowVisibleAsync(Guid workflowId, CancellationToken ct)
    {
        var lookup = await _workflowProjects.FindAsync(Tenant(), workflowId, ct).ConfigureAwait(false);
        if (lookup.Exists && !await _projectAccess.CanAccessAsync(lookup.ProjectId, ct).ConfigureAwait(false))
        {
            throw new StudioWorkflowNotFoundException(workflowId);
        }
    }

    /// <summary>Project membership gate for comment-addressed routes: a comment on a workflow in a hidden project throws the same WorkflowCommentNotFoundException a missing comment does.</summary>
    /// <param name="commentId">The comment being addressed.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task EnsureCommentVisibleAsync(Guid commentId, CancellationToken ct)
    {
        var lookup = await _projectScopes.OfWorkflowCommentAsync(Tenant(), commentId, ct).ConfigureAwait(false);
        if (lookup.Exists && !await _projectAccess.CanAccessAsync(lookup.ProjectId, ct).ConfigureAwait(false))
        {
            throw new WorkflowCommentNotFoundException(commentId);
        }
    }

    private Guid Tenant() => _tenantContext.Current.Value;

    /// <summary>The calling user from the validated "sub" claim.</summary>
    /// <exception cref="InvalidOperationException">No valid 'sub' claim.</exception>
    private Guid User_()
    {
        var sub = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(sub, out var id) && id != Guid.Empty ? id : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
