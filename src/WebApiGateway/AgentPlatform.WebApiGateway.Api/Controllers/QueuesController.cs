// File: QueuesController.cs
// Route authorization (build-platform-api-consolidation): every write declares the SAME permission code the service checks inside (defence in depth; the service check stays). Reads stay authenticated-only because no *.view code exists and the service scopes what each member sees.
// Added 2026-10-29 (Tier 5). Translates HTTP <-> the real Work Queues Service (Tier 4) calls -
// authorization (queues.manage) is enforced inside IWorkQueueManagementService/IQueueWriter
// themselves. See ProjectsController.cs's header for why this returns Application DTOs directly.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Queues module: list/create queues, list/add items.</summary>
[ApiController]
[Route("api/v1/queues")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class QueuesController : ControllerBase
{
    private readonly IWorkQueueManagementService _management;
    private readonly IQueueWriter _writer;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectScopeReader _projectScopes;

    /// <summary>Creates the controller.</summary>
    /// <param name="projectAccess">Per-request project membership: queues of projects the caller is not a member of are hidden.</param>
    /// <param name="projectScopes">Resolves a queue's project before it is touched.</param>
    public QueuesController(IWorkQueueManagementService management, IQueueWriter writer, CallerProjectAccess projectAccess, IProjectScopeReader projectScopes)
    {
        _management = management;
        _writer = writer;
        _projectAccess = projectAccess;
        _projectScopes = projectScopes;
    }

    /// <summary>Lists queues in the ambient tenant, each with live per-status item counts,
    /// optionally narrowed to one project via <c>?projectId=</c> (added 2026-10-30, flat project
    /// scoping).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? projectId)
    {
        // Project membership: the list is narrowed to the caller's projects (plus queues with no project) before it leaves
        // the controller; a project filter the caller cannot reach therefore yields an empty list, like an unknown project.
        var queues = await _management.ListQueuesAsync(projectId).ConfigureAwait(false);
        var scope = await _projectAccess.GetScopeAsync(HttpContext.RequestAborted).ConfigureAwait(false);
        return Ok(queues.Where(q => scope.AllowsOrUnassigned(q.ProjectId)).ToList());
    }

    /// <summary>Project membership gate for queue-addressed routes: a queue in a project the caller cannot reach is the same QueueNotFoundException a missing queue produces.</summary>
    /// <param name="queueId">The queue being addressed.</param>
    private async Task EnsureQueueVisibleAsync(Guid queueId)
    {
        var queueProject = await _projectScopes.OfQueueAsync(TenantId(), queueId, HttpContext.RequestAborted).ConfigureAwait(false);
        if (queueProject.Exists && !await _projectAccess.CanAccessAsync(queueProject.ProjectId, HttpContext.RequestAborted).ConfigureAwait(false))
        {
            throw new QueueNotFoundException(queueId);
        }
    }

    /// <summary>The caller tenant from the validated tenant context.</summary>
    private Guid TenantId() => HttpContext.RequestServices.GetRequiredService<AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor>().Current.Value;

    /// <summary>Creates a queue. Requires <c>queues.manage</c>. Returns 404 for a project id that is
    /// missing or belongs to another tenant (indistinguishable), and 409 for a duplicate queue name.</summary>
    [Audited(GatewayAuditEventTypes.QueueCreated)]
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageQueues)]
    public async Task<IActionResult> Create([FromBody] CreateQueueRequest request)
    {
        try
        {
            // Project membership for a queue created in a project is enforced in the Queues service through its project validator
            // (after the persona check, so a caller without the permission still gets 403).
            var queueId = await _management.CreateQueueAsync(request.Name, request.MaxRetries, request.ProjectId).ConfigureAwait(false);
            return Created($"/api/v1/queues/{queueId}", new { queueId });
        }
        catch (QueueAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (QueueProjectNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (QueueNameAlreadyExistsException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }

    /// <summary>Lists one queue's items, newest first, as a page: <c>{ items, totalCount, page, pageSize }</c>.
    /// Optional <c>?status=</c> (New, InProgress, Successful, Failed, Abandoned, case-insensitive)
    /// narrows both the items and the count; an unknown status is 400. Each item carries retryCount,
    /// exceptionMessage, startedAt and endedAt, plus batchId, addedByRunId and result (build-queue-dispatch). Optional <c>?batchId=</c> keeps only the items of that batch
    /// (1 to 100 characters, no control characters; a bad value is 400).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse the optional status name; an unrecognised or numeric value is rejected with 400. Refuse an unsafe batch id with 400.
    /// 2. Clamp the page size to 1..200 and ask the service for the page plus the total count.
    /// 3. A missing or foreign queue is 404.
    /// </remarks>
    [HttpGet("{queueId:guid}/items")]
    public async Task<IActionResult> ListItems(Guid queueId, [FromQuery] int page = 0, [FromQuery] int pageSize = 50, [FromQuery] string? status = null, [FromQuery] string? batchId = null)
    {
        if (batchId is not null && !AgentPlatform.QueuesService.Domain.Dispatch.QueueDispatchRules.IsSafeLabel(batchId, AgentPlatform.QueuesService.Domain.Dispatch.QueueDispatchRules.MaxBatchIdLength))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The batch id filter is not valid.");
        }

        QueueItemStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (int.TryParse(status, out _) || !Enum.TryParse<QueueItemStatus>(status, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Unknown status '{status}'. Use New, InProgress, Successful, Failed or Abandoned.");
            }

            statusFilter = parsed;
        }

        try
        {
            await EnsureQueueVisibleAsync(queueId).ConfigureAwait(false);
            return Ok(await _management.ListItemsPageAsync(queueId, page, Math.Clamp(pageSize, 1, 200), statusFilter, batchId).ConfigureAwait(false));
        }
        catch (QueueNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Re-queues a Failed or Abandoned item back to New with its retry count reset. Requires
    /// <c>queues.manage</c> (403 before any lookup). 204 on success; 404 for an unknown, foreign or
    /// wrong-queue item (indistinguishable); 409 when the item is not Failed or Abandoned.</summary>
    [Audited(GatewayAuditEventTypes.QueueItemRequeued)]
    [HttpPost("{queueId:guid}/items/{itemId:guid}/requeue")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageQueues)]
    public async Task<IActionResult> RequeueItem(Guid queueId, Guid itemId)
    {
        try
        {
            var queueProject = await _projectScopes.OfQueueAsync(TenantId(), queueId, HttpContext.RequestAborted).ConfigureAwait(false);
            if (queueProject.Exists && !await _projectAccess.CanAccessAsync(queueProject.ProjectId, HttpContext.RequestAborted).ConfigureAwait(false))
            {
                throw new QueueItemNotFoundException(itemId);
            }

            await _management.RequeueItemAsync(itemId, queueId).ConfigureAwait(false);
            return NoContent();
        }
        catch (QueueAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (QueueItemNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
        catch (QueueItemNotRequeueableException ex)
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message);
        }
    }

    /// <summary>Adds an item to a queue. Requires <c>queues.manage</c>; idempotent when Reference is supplied.</summary>
    [Audited(GatewayAuditEventTypes.QueueItemAdded)]
    [HttpPost("{queueId:guid}/items")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageQueues)]
    public async Task<IActionResult> AddItem(Guid queueId, [FromBody] AddQueueItemRequest request)
    {
        try
        {
            await EnsureQueueVisibleAsync(queueId).ConfigureAwait(false);
            var itemId = await _writer.AddItemAsync(queueId, request.SpecificContentJson, request.Reference, request.Priority, request.DueDate).ConfigureAwait(false);
            return Created($"/api/v1/queues/{queueId}/items/{itemId}", new { itemId });
        }
        catch (QueueAuthorizationException ex)
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: ex.Message);
        }
        catch (QueueNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }
}

/// <summary>Wire request for <see cref="QueuesController.Create"/>.</summary>
public sealed record CreateQueueRequest(string Name, int MaxRetries, Guid? ProjectId);

/// <summary>Wire request for <see cref="QueuesController.AddItem"/>.</summary>
public sealed record AddQueueItemRequest(string SpecificContentJson, string? Reference, int Priority, DateTime? DueDate);
