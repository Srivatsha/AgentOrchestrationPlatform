// File: WorkflowLayoutsController.cs
// HTTP entry point for a workflow's saved Studio canvas layout (hand-dragged node positions).
// Permissions: reading a layout needs workflows.view, saving one needs workflows.author.
// Positions are kept out of the versioned graph document on purpose - see
// 0021_Studio_WorkflowLayoutsSchemaAndTable.sql - so saving a layout never creates a workflow version.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Reads and writes the per-workflow canvas layout.</summary>
[ApiController]
[Route("api/v1/workflow-studio/layouts")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class WorkflowLayoutsController : ControllerBase
{
    private readonly IWorkflowLayoutStore _store;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IWorkflowProjectReader _workflowProjects;

    /// <summary>Creates the controller.</summary>
    /// <param name="store">The layout store.</param>
    /// <param name="tenantContext">The ambient, claims-populated tenant accessor.</param>
    /// <param name="projectAccess">Per-request project membership.</param>
    /// <param name="workflowProjects">Resolves the project of the workflow the layout belongs to.</param>
    public WorkflowLayoutsController(IWorkflowLayoutStore store, ITenantContextAccessor tenantContext, CallerProjectAccess projectAccess, IWorkflowProjectReader workflowProjects)
    {
        _store = store;
        _tenantContext = tenantContext;
        _projectAccess = projectAccess;
        _workflowProjects = workflowProjects;
    }

    /// <summary>Loads the saved layout for a workflow.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>200 with the layout, or 404 if none was ever saved (the client treats this as "use the auto layout").</returns>
    [HttpGet("{workflowId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewWorkflow)]
    public async Task<IActionResult> Get(Guid workflowId, CancellationToken ct)
    {
        // Project membership: a workflow in a project the caller cannot reach reads exactly like a workflow with no saved layout.
        var layout = await WorkflowVisibleAsync(workflowId, ct).ConfigureAwait(false)
            ? await _store.GetAsync(workflowId, ResolveTenantId(), ct).ConfigureAwait(false)
            : null;
        return layout is null
            ? Problem(statusCode: StatusCodes.Status404NotFound, title: $"No saved layout for workflow '{workflowId}'.")
            : Ok(layout);
    }

    /// <summary>Creates or replaces a workflow's layout.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="request">The full layout.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>200 with the stored layout, 400 for a bad body, 404 if the workflow is not visible to this tenant.</returns>
    [NotAudited("Canvas node positions only (cosmetic layout); no workflow definition, version, permission or credential changes.")]
    [HttpPut("{workflowId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanAuthorWorkflow)]
    public async Task<IActionResult> Put(Guid workflowId, [FromBody] SaveWorkflowLayoutHttpRequest request, CancellationToken ct)
    {
        try
        {
            if (!await WorkflowVisibleAsync(workflowId, ct).ConfigureAwait(false))
            {
                throw new WorkflowLayoutWorkflowNotFoundException(workflowId);
            }

            var stored = await _store.PutAsync(
                workflowId, ResolveTenantId(), ResolveUserId(),
                request.Positions ?? new Dictionary<string, NodeLayoutPosition>(),
                request.Direction ?? "horizontal", ct).ConfigureAwait(false);
            return Ok(stored);
        }
        catch (WorkflowLayoutWorkflowNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: ex.Message);
        }
    }

    /// <summary>Resolves the calling tenant from the ambient accessor.</summary>
    /// <summary>Whether the workflow's project is reachable by the caller; a missing workflow, or one with no project, is left to the normal path.</summary>
    /// <param name="workflowId">The workflow the layout belongs to.</param>
    /// <param name="ct">Cancellation.</param>
    private async Task<bool> WorkflowVisibleAsync(Guid workflowId, CancellationToken ct)
    {
        var lookup = await _workflowProjects.FindAsync(ResolveTenantId(), workflowId, ct).ConfigureAwait(false);
        return !lookup.Exists || await _projectAccess.CanAccessAsync(lookup.ProjectId, ct).ConfigureAwait(false);
    }

    private Guid ResolveTenantId() => _tenantContext.Current.Value;

    /// <summary>Resolves the calling user from the validated "sub" claim, never the body.</summary>
    /// <exception cref="InvalidOperationException">The authenticated request has no valid 'sub' claim.</exception>
    private Guid ResolveUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(subClaim, out var userId) && userId != Guid.Empty
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
