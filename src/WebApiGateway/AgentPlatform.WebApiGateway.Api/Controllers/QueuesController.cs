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
    private readonly IQueueItemExporter _exporter;
    private readonly IQueueWriter _writer;
    private readonly CallerProjectAccess _projectAccess;
    private readonly IProjectScopeReader _projectScopes;

    /// <summary>Creates the controller.</summary>
    /// <param name="projectAccess">Per-request project membership: queues of projects the caller is not a member of are hidden.</param>
    /// <param name="projectScopes">Resolves a queue's project before it is touched.</param>
    /// <param name="exporter">Plans and streams the CSV export of a queue's items.</param>
    public QueuesController(IWorkQueueManagementService management, IQueueWriter writer, CallerProjectAccess projectAccess, IProjectScopeReader projectScopes, IQueueItemExporter exporter)
    {
        _management = management;
        _exporter = exporter;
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
    public async Task<IActionResult> ListItems(Guid queueId, [FromQuery] int page = 0, [FromQuery] int pageSize = 50, [FromQuery] string? status = null, [FromQuery] string? batchId = null, [FromQuery] string? category = null)
    {
        if (!TryReadCategory(category, out var categoryFilter))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The category filter must be business or system.");
        }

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
            return Ok(await _management.ListItemsPageAsync(queueId, page, Math.Clamp(pageSize, 1, 200), statusFilter, batchId, categoryFilter).ConfigureAwait(false));
        }
        catch (QueueNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }
    }

    /// <summary>Reads one item with its full attempts history: <c>{ item, attempts }</c>. A missing, foreign, wrong-queue or unreachable-project item is the same 404.</summary>
    /// <remarks>Steps: apply the project gate for the queue; read the item through the tenant-filtered service; 404 for either not-found exception.</remarks>
    [HttpGet("{queueId:guid}/items/{itemId:guid}")]
    public async Task<IActionResult> GetItem(Guid queueId, Guid itemId)
    {
        try
        {
            await EnsureQueueVisibleAsync(queueId).ConfigureAwait(false);
            return Ok(await _management.GetItemDetailAsync(queueId, itemId).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is QueueNotFoundException or QueueItemNotFoundException)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The queue item was not found.");
        }
    }

    /// <summary>The most rows one CSV export returns (the same cap as the audit export).</summary>
    public const int ExportRowCap = 10_000;

    /// <summary>Exports a queue's items as CSV (same filters as the list: status, batchId, category), newest first, at most 10,000 rows.
    /// Same access as listing: the project gate decides, an unreachable queue is the same 404 as a missing one. The export is audited BEFORE any byte is written (required): counts, the
    /// column count, truncation and the filter codes only, never a value. The file name is fixed; every cell is quoted and a leading = + - @ tab or CR is neutralised.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Validate the filters (400 for an unknown status, an unsafe batch id or a category other than business or system).
    /// 2. Apply the project gate and PLAN the export: ids, truncation and the frozen column set (404 for a missing or unreachable queue).
    /// 3. Write the audit record with the counts (a failure here is 503 and nothing is returned).
    /// 4. Send the headers (text/csv, attachment, fixed name, no-store, row cap and truncation) and stream the rows.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.QueueItemsExported, Required = true)]
    [HttpGet("{queueId:guid}/items/export")]
    public async Task<IActionResult> ExportItems(Guid queueId, [FromQuery] string? status = null, [FromQuery] string? batchId = null, [FromQuery] string? category = null, CancellationToken cancellationToken = default)
    {
        if (batchId is not null && !AgentPlatform.QueuesService.Domain.Dispatch.QueueDispatchRules.IsSafeLabel(batchId, AgentPlatform.QueuesService.Domain.Dispatch.QueueDispatchRules.MaxBatchIdLength))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The batch id filter is not valid.");
        }

        if (!TryReadCategory(category, out var categoryFilter))
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The category filter must be business or system.");
        }

        QueueItemStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (int.TryParse(status, out _) || !Enum.TryParse<QueueItemStatus>(status, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed))
            {
                return Problem(statusCode: StatusCodes.Status400BadRequest, title: "Unknown status. Use New, InProgress, Successful, Failed or Abandoned.");
            }

            statusFilter = parsed;
        }

        QueueItemExportPlan plan;
        try
        {
            await EnsureQueueVisibleAsync(queueId).ConfigureAwait(false);
            plan = await _exporter.PlanAsync(queueId, statusFilter, batchId, categoryFilter, ExportRowCap, cancellationToken).ConfigureAwait(false);
        }
        catch (QueueNotFoundException ex)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: ex.Message);
        }

        HttpContext.AuditFacts()
            .Set("queueId", queueId)
            .Set("returned", plan.RowCount)
            .Set("columns", plan.ColumnCount)
            .Set("truncated", plan.Truncated)
            .Set("hasBatchFilter", batchId is not null)
            .Set("filterStatus", statusFilter?.ToString())
            .Set("filterCategory", categoryFilter);
        await HttpContext.RequireAuditAsync(cancellationToken).ConfigureAwait(false);

        Response.ContentType = "text/csv; charset=utf-8";
        Response.Headers.ContentDisposition = "attachment; filename=\"work-queue-items.csv\"";
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Export-Row-Cap"] = ExportRowCap.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers["X-Export-Truncated"] = plan.Truncated ? "true" : "false";
        await using var writer = new StreamWriter(Response.Body, new System.Text.UTF8Encoding(false), 16 * 1024, leaveOpen: true);
        await plan.WriteAsync(writer, cancellationToken).ConfigureAwait(false);
        return new EmptyResult();
    }

    /// <summary>Reads the optional category filter: null, business or system (any case) gives Business or System; anything else is refused.</summary>
    /// <param name="category">The query value.</param>
    /// <param name="normalised">null, "Business" or "System".</param>
    /// <returns>True when acceptable.</returns>
    private static bool TryReadCategory(string? category, out string? normalised)
    {
        normalised = null;
        if (string.IsNullOrWhiteSpace(category))
        {
            return true;
        }

        if (string.Equals(category, "business", StringComparison.OrdinalIgnoreCase))
        {
            normalised = "Business";
            return true;
        }

        if (string.Equals(category, "system", StringComparison.OrdinalIgnoreCase))
        {
            normalised = "System";
            return true;
        }

        return false;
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
