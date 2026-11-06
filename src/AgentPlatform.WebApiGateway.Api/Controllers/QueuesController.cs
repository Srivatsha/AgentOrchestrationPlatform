// File: QueuesController.cs
// Added 2026-10-29 (Tier 5). Translates HTTP <-> the real Work Queues Service (Tier 4) calls -
// authorization (queues.manage) is enforced inside IWorkQueueManagementService/IQueueWriter
// themselves. See ProjectsController.cs's header for why this returns Application DTOs directly.

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for the Queues module: list/create queues, list/add items.</summary>
[ApiController]
[Route("api/v1/queues")]
[Authorize]
public sealed class QueuesController : ControllerBase
{
    private readonly IWorkQueueManagementService _management;
    private readonly IQueueWriter _writer;

    /// <summary>Creates the controller.</summary>
    public QueuesController(IWorkQueueManagementService management, IQueueWriter writer)
    {
        _management = management;
        _writer = writer;
    }

    /// <summary>Lists queues in the ambient tenant, each with live per-status item counts,
    /// optionally narrowed to one project via <c>?projectId=</c> (added 2026-10-30, flat project
    /// scoping).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] Guid? projectId) => Ok(await _management.ListQueuesAsync(projectId).ConfigureAwait(false));

    /// <summary>Creates a queue. Requires <c>queues.manage</c>. Returns 404 for a project id that is
    /// missing or belongs to another tenant (indistinguishable), and 409 for a duplicate queue name.</summary>
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateQueueRequest request)
    {
        try
        {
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

    /// <summary>Lists one queue's items, newest first.</summary>
    [HttpGet("{queueId:guid}/items")]
    public async Task<IActionResult> ListItems(Guid queueId, [FromQuery] int page = 0, [FromQuery] int pageSize = 50)
    {
        try
        {
            return Ok(await _management.ListItemsAsync(queueId, page, Math.Clamp(pageSize, 1, 200)).ConfigureAwait(false));
        }
        catch (QueueNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Adds an item to a queue. Requires <c>queues.manage</c>; idempotent when Reference is supplied.</summary>
    [HttpPost("{queueId:guid}/items")]
    public async Task<IActionResult> AddItem(Guid queueId, [FromBody] AddQueueItemRequest request)
    {
        try
        {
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
