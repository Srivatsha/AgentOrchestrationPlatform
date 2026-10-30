// File: ApprovalsController.cs
// The HTTP endpoint backing component-technical-specification.md §1's IApprovalClient.resolve -
// see Application/Interfaces/IApprovalTaskService.cs's file header for why this depends on a
// MIRROR of build-approvals-hitl's real interface, not its implementation, and
// Infrastructure/ExternalServices/UnavailableApprovalTaskService.cs for why calling this honestly
// reports 503 until that sibling chunk lands a real backing service. The route and contract exist
// now, stable, for Console/Studio to build against - only the backing implementation is deferred.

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
using System.Security.Claims;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for resolving human-in-the-loop approval tasks.</summary>
[ApiController]
[Route("api/v1/approvals")]
[Authorize]
public sealed class ApprovalsController : ControllerBase
{
    /// <summary>The (currently mirrored/placeholder) approval task service - see this file's own header.</summary>
    private readonly IApprovalTaskService _approvalTaskService;
    /// <summary>Rejects a malformed <see cref="ResolveApprovalHttpRequest"/> before it reaches <see cref="_approvalTaskService"/>.</summary>
    private readonly IValidator<ResolveApprovalHttpRequest> _resolveValidator;
    /// <summary>Added 2026-10-30, for <see cref="ListPending"/> only - see IApprovalTaskListReader.cs's own header.</summary>
    private readonly IApprovalTaskListReader _listReader;

    /// <summary>Creates the controller over the (currently mirrored/placeholder) approval task service and its request validator.</summary>
    /// <param name="approvalTaskService">See this file's own header for the mirror/placeholder status of this dependency.</param>
    /// <param name="resolveValidator">Rejects a malformed <see cref="ResolveApprovalHttpRequest"/> before it reaches <paramref name="approvalTaskService"/>.</param>
    /// <param name="listReader">Read-only listing, used only by <see cref="ListPending"/>.</param>
    public ApprovalsController(IApprovalTaskService approvalTaskService, IValidator<ResolveApprovalHttpRequest> resolveValidator, IApprovalTaskListReader listReader)
    {
        _approvalTaskService = approvalTaskService;
        _resolveValidator = resolveValidator;
        _listReader = listReader;
    }

    /// <summary>
    /// Added 2026-10-30: lists Pending approval tasks for the ambient tenant. The
    /// <paramref name="assignee"/> query parameter is accepted (matching §1's
    /// `listPendingTasks(assignee)` contract) but not yet filtered on - see
    /// `IApprovalTaskListReader.cs`'s own header for why AssigneeRule cannot yet be resolved
    /// against a literal user id.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadRun)]
    public async Task<IActionResult> ListPending([FromQuery] string? assignee)
    {
        var tenantId = ResolveTenantId();
        var tasks = await _listReader.ListPendingAsync(tenantId).ConfigureAwait(false);

        return Ok(tasks.Select(t => new ApprovalTaskHttpResponse(
            t.TaskId,
            t.RunId,
            assignee ?? t.AssigneeRule,
            $"Approval required at node '{t.NodeId}'",
            t.CreatedAt,
            t.SlaDeadline,
            t.Status)));
    }

    /// <summary>Resolves the calling tenant from the ambient, claims-populated Multi-Tenancy accessor.</summary>
    private TenantId ResolveTenantId() =>
        new(HttpContext.RequestServices
            .GetRequiredService<AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor>()
            .Current.Value);

    /// <summary>
    /// Resolves a pending approval task.
    /// </summary>
    /// <param name="taskId">The task to resolve.</param>
    /// <param name="request">The decision and optional comment. Validated by <c>ResolveApprovalHttpRequestValidator</c>.</param>
    /// <returns>204 on success, 409 if already resolved, 503 if the Approvals service is not yet integrated.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the calling user's id server-side from the validated "sub" claim - never from
    ///    the request body.
    /// 2. Map the wire-level decision string ("approved"/"rejected") into ApprovalDecision.
    /// 3. Call IApprovalTaskService.ResolveAsync; map TaskAlreadyResolvedException to 409 per
    ///    §1's own doc comment ("surface 'already handled' rather than a generic error - this is
    ///    an expected race, not a failure"); map ApprovalsServiceNotYetIntegratedException to 503
    ///    with its own explicit, honest message.
    /// </remarks>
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

        var resolverUserId = ResolveUserId();
        var decision = request.Decision == "approved" ? ApprovalDecision.Approved : ApprovalDecision.Rejected;

        try
        {
            await _approvalTaskService.ResolveAsync(parsedTaskId, decision, resolverUserId, request.Comment).ConfigureAwait(false);
            return NoContent();
        }
        catch (TaskAlreadyResolvedException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
        catch (ApprovalsServiceNotYetIntegratedException ex)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: ex.Message);
        }
    }

    /// <summary>Resolves the calling user from the validated "sub" claim.</summary>
    /// <returns>The authenticated caller's <see cref="UserId"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the "sub" claim is missing or malformed
    /// on an otherwise-authenticated request - a configuration/token-issuance defect, not a normal
    /// caller error, since [Authorize] already guarantees an authenticated principal reached here.</exception>
    private UserId ResolveUserId()
    {
        var subClaim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return UserId.TryParse(subClaim, out var userId)
            ? userId
            : throw new InvalidOperationException("Authenticated request has no valid 'sub' claim.");
    }
}
