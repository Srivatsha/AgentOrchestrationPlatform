// File: ApprovalTaskEndpoints.cs
// The thin wire-level surface over IApprovalTaskService/IApprovalTaskQuery - every handler maps a
// wire contract to/from an Application model and back, per the Project structure convention
// ("a Domain entity is never serialized directly over the wire"). Exception-to-status-code mapping
// lives here (the one place HTTP semantics belong), not in the Application layer, which stays
// transport-agnostic.
//
// Principal kinds (build-platform-api-consolidation): every route declares who may call it and what they must hold.
//   SERVICE routes live ONLY under /internal/v1 and name a svc.* permission held by the registered service account
//   (the Agent Runner): create a task, close a cancelled run's tasks. A user token is refused there.
//   PERSON routes live under /api/v1 and name a user principal: resolving needs the approvals.resolve persona
//   permission; reading a task or the inbox lists is open to any signed-in user because the assignee rule and project
//   membership inside the service decide what each person sees. A service token is refused there.
// A service call acts for exactly ONE tenant (the token's tenant); the service confirms the run in the request belongs
// to that tenant and answers a foreign or missing run with the same 404.

namespace AgentPlatform.ApprovalsHitl.Api.Endpoints;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.ApprovalsHitl.Api.Audit;
using System.Security.Claims;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using AgentPlatform.ApprovalsHitl.Api.Contracts;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

/// <summary>The permission codes the Approvals routes declare.</summary>
public static class ApprovalPermissions
{
    /// <summary>User permission to resolve a task (seeded in tenancy.Permissions).</summary>
    public const string Resolve = "approvals.resolve";

    /// <summary>Service permission to create an approval task (seeded in tenancy.ServicePermissions; held by agent-runner).</summary>
    public const string ServiceCreate = "svc.approval-tasks.create";

    /// <summary>Service permission to close a cancelled run's tasks (held by agent-runner).</summary>
    public const string ServiceCancelForRun = "svc.approval-tasks.cancel-for-run";
}

/// <summary>Maps the approval-task HTTP endpoints.</summary>
public static class ApprovalTaskEndpoints
{
    /// <summary>The path prefix of the service-only routes (the network policy restricts it to the execution zone).</summary>
    public const string InternalPrefix = "/internal/v1/approval-tasks";

    /// <summary>
    /// Registers the internal service routes <c>POST /internal/v1/approval-tasks</c> and
    /// <c>POST /internal/v1/approval-tasks/cancel-for-run</c>, and the person routes
    /// <c>POST /api/v1/approval-tasks/{id}/resolve</c>, <c>GET /api/v1/approval-tasks/{id}</c>,
    /// <c>GET /api/v1/approval-tasks/pending</c> and <c>GET /api/v1/approval-tasks/closed</c>.
    /// </summary>
    /// <param name="app">The endpoint route builder to register against.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapApprovalTaskEndpoints(this IEndpointRouteBuilder app)
    {
        // Service-only: the Runner (service token) raises a task and closes a cancelled run's tasks.
        var internalGroup = app.MapGroup(InternalPrefix);
        internalGroup.MapPost("/", CreateAsync).Audited(ApprovalsAuditEventTypes.TaskAssigned).RequireCaller(PrincipalKind.Service, ApprovalPermissions.ServiceCreate);
        internalGroup.MapPost("/cancel-for-run", CancelForRunAsync).Audited(ApprovalsAuditEventTypes.TasksCancelledForRun).RequireCaller(PrincipalKind.Service, ApprovalPermissions.ServiceCancelForRun);

        // Person-only: a user token. The resolver is the token's "sub", never the body.
        var group = app.MapGroup("/api/v1/approval-tasks");
        group.MapPost("/{id:guid}/resolve", ResolveAsync).Audited(ApprovalsAuditEventTypes.TaskResolved, idAttribute: "taskId").RequireCaller(PrincipalKind.User, ApprovalPermissions.Resolve);
        group.MapGet("/{id:guid}", GetByIdAsync).RequireCaller(PrincipalKind.User);
        group.MapGet("/pending", GetPendingForAssigneeAsync).RequireCaller(PrincipalKind.User);
        group.MapGet("/closed", GetClosedAsync).RequireCaller(PrincipalKind.User);

        return app;
    }

    /// <summary>Reads the validated caller's user id from the "sub" claim (the route's policy already guarantees a user principal).</summary>
    /// <param name="principal">The authenticated principal.</param>
    /// <param name="userId">The parsed id.</param>
    /// <returns><see langword="true"/> when a valid GUID subject is present.</returns>
    public static bool TryGetCallerId(ClaimsPrincipal principal, out Guid userId)
    {
        var sub = principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(sub, out userId);
    }

    /// <summary>Handles task creation - called by the Runner when a workflow run pauses on an approval node.</summary>
    private static async Task<IResult> CreateAsync(CreateApprovalTaskContract request, IApprovalTaskService service, HttpContext http)
    {
        try
        {
            var taskId = await service.CreateAsync(new CreateApprovalTaskRequest(
                new RunId(request.RunId), request.NodeId, request.AssigneeRule, TimeSpan.FromMinutes(request.SlaWindowMinutes)));
            http.AuditFacts().Set("taskId", taskId.Value); // build-platform-audit: approvals.task.assigned carries the task id (never the assignee rule)

            return Results.Created($"{InternalPrefix}/{taskId.Value}", new ApprovalTaskCreatedContract(taskId.Value));
        }
        catch (InvalidAssigneeRuleException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (ApprovalRunNotFoundException)
        {
            // The run is missing or belongs to another tenant than the token's acting tenant: the same 404.
            return Results.NotFound();
        }
    }

    /// <summary>Handles a human's resolution decision.</summary>
    private static async Task<IResult> ResolveAsync(Guid id, ResolveApprovalTaskContract request, ClaimsPrincipal caller, IApprovalTaskService service, HttpContext http)
    {
        if (!TryGetCallerId(caller, out var resolverUserId))
        {
            return Results.Unauthorized();
        }

        try
        {
            if (!Enum.TryParse<ApprovalDecision>(request.Decision, ignoreCase: true, out var decision) || !Enum.IsDefined(decision))
            {
                return Results.BadRequest(new { error = $"'{request.Decision}' is not a valid decision." });
            }

            http.AuditFacts().Set("decision", decision.ToString()); // build-platform-audit: the enum name only; the comment is never recorded
            await service.ResolveAsync(new ApprovalTaskId(id), decision, new UserId(resolverUserId), request.Comment);
            return Results.NoContent();
        }
        catch (ApprovalTaskNotFoundException)
        {
            return Results.NotFound();
        }
        catch (ApprovalAuthorizationException)
        {
            return Results.Forbid();
        }
        catch (TaskAlreadyResolvedException)
        {
            // Per component-technical-specification.md §5: "callers should treat this as a benign
            // 'someone else already handled it,' not a failure" - Conflict (409), not an error status.
            return Results.Conflict(new { message = "This task was already resolved." });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { error = $"'{request.Decision}' is not a valid decision." });
        }
    }

    /// <summary>
    /// Reads one task's full detail, for a caller who may see it: the one who resolved it, a holder of the
    /// override role, or someone its assignee rule matches. Anyone else gets the same 404 as for a task
    /// that does not exist, so a task id cannot be probed.
    /// </summary>
    private static async Task<IResult> GetByIdAsync(Guid id, ClaimsPrincipal caller, IApprovalTaskQuery query)
    {
        if (!TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var detail = await query.GetByIdVisibleToAsync(new ApprovalTaskId(id), new UserId(userId));
        return detail is null ? Results.NotFound() : Results.Ok(ToContract(detail));
    }

    /// <summary>Lists every Pending task the CALLER may resolve (the validated token's subject, never a query parameter).</summary>
    private static async Task<IResult> GetPendingForAssigneeAsync(ClaimsPrincipal caller, IApprovalTaskQuery query)
    {
        if (!TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var summaries = await query.GetPendingForAssigneeAsync(new UserId(userId));
        return Results.Ok(summaries.Select(s => new ApprovalTaskSummaryContract(s.ApprovalTaskId.Value, s.RunId.Value, s.NodeId, s.SlaDeadline, s.CreatedAt)).ToList());
    }

    /// <summary>Lists closed (Resolved or Cancelled) tasks the caller may see - the inbox's "resolved" view.</summary>
    private static async Task<IResult> GetClosedAsync(ClaimsPrincipal caller, IApprovalTaskQuery query, int limit = 50)
    {
        if (!TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var details = await query.GetClosedVisibleToAsync(new UserId(userId), limit);
        return Results.Ok(details.Select(ToContract).ToList());
    }

    /// <summary>Closes a cancelled run's pending tasks. Service token only; the tenant comes from the token.</summary>
    private static async Task<IResult> CancelForRunAsync(CancelApprovalTasksForRunContract request, IApprovalTaskService service)
    {
        try
        {
            var closed = await service.CancelForRunAsync(new RunId(request.RunId));
            return Results.Ok(new CancelApprovalTasksForRunResultContract(closed));
        }
        catch (ApprovalRunNotFoundException)
        {
            // A foreign run and a missing run are the same 404 (the token acts for one tenant only).
            return Results.NotFound();
        }
    }

    /// <summary>Maps an approval task's detail to the internal wire contract the Runner reads (ids as GUIDs, the status as its code).</summary>
    /// <param name="d">The task detail from the Approvals service.</param>
    /// <returns>The contract.</returns>
    private static ApprovalTaskDetailContract ToContract(ApprovalTaskDetail d) => new(
        d.ApprovalTaskId.Value,
        d.RunId.Value,
        d.NodeId,
        d.AssigneeRule,
        d.Status.ToCode(),
        d.SlaDeadline,
        d.CreatedAt,
        d.ResolvedBy?.Value,
        d.Decision?.ToCode(),
        d.Comment,
        d.ResolvedAt);
}
