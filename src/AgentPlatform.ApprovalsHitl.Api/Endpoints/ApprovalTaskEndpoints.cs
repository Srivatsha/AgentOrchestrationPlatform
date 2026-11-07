// File: ApprovalTaskEndpoints.cs
// The thin wire-level surface over IApprovalTaskService/IApprovalTaskQuery - every handler maps a
// wire contract to/from an Application model and back, per the Project structure convention
// ("a Domain entity is never serialized directly over the wire"). Exception-to-status-code mapping
// lives here (the one place HTTP semantics belong), not in the Application layer, which stays
// transport-agnostic.

namespace AgentPlatform.ApprovalsHitl.Api.Endpoints;

using System.Security.Claims;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.ApprovalsHitl.Api.Contracts;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Maps the approval-task HTTP endpoints.</summary>
public static class ApprovalTaskEndpoints
{
    /// <summary>
    /// Registers <c>POST /api/v1/approval-tasks</c>, <c>POST /api/v1/approval-tasks/{id}/resolve</c>,
    /// <c>GET /api/v1/approval-tasks/{id}</c>, and <c>GET /api/v1/approval-tasks/pending</c>.
    /// </summary>
    /// <param name="app">The endpoint route builder to register against.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapApprovalTaskEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/approval-tasks");

        // Service-only: the Runner (service token) raises a task and closes a cancelled run's tasks.
        group.MapPost("/", CreateAsync).RequireAuthorization(ApprovalsAuthPolicies.Service);
        group.MapPost("/cancel-for-run", CancelForRunAsync).RequireAuthorization(ApprovalsAuthPolicies.Service);

        // Caller-only: a person (user token). The resolver is the token's "sub", never the body.
        group.MapPost("/{id:guid}/resolve", ResolveAsync).RequireAuthorization(ApprovalsAuthPolicies.Caller);
        group.MapGet("/{id:guid}", GetByIdAsync).RequireAuthorization(ApprovalsAuthPolicies.Caller);
        group.MapGet("/pending", GetPendingForAssigneeAsync).RequireAuthorization(ApprovalsAuthPolicies.Caller);
        group.MapGet("/closed", GetClosedAsync).RequireAuthorization(ApprovalsAuthPolicies.Caller);

        return app;
    }

    /// <summary>Handles task creation - typically called by the orchestration engine when a workflow run pauses on an approval node.</summary>
    private static async Task<IResult> CreateAsync(CreateApprovalTaskContract request, IApprovalTaskService service)
    {
        try
        {
            var taskId = await service.CreateAsync(new CreateApprovalTaskRequest(
                new RunId(request.RunId), request.NodeId, request.AssigneeRule, TimeSpan.FromMinutes(request.SlaWindowMinutes)));

            return Results.Created($"/api/v1/approval-tasks/{taskId.Value}", new ApprovalTaskCreatedContract(taskId.Value));
        }
        catch (InvalidAssigneeRuleException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>Handles a human's resolution decision.</summary>
    private static async Task<IResult> ResolveAsync(Guid id, ResolveApprovalTaskContract request, ClaimsPrincipal caller, IApprovalTaskService service)
    {
        if (!ApprovalsAuthenticationExtensions.TryGetCallerId(caller, out var resolverUserId))
        {
            return Results.Unauthorized();
        }

        try
        {
            if (!Enum.TryParse<ApprovalDecision>(request.Decision, ignoreCase: true, out var decision) || !Enum.IsDefined(decision))
            {
                return Results.BadRequest(new { error = $"'{request.Decision}' is not a valid decision." });
            }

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
        if (!ApprovalsAuthenticationExtensions.TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var detail = await query.GetByIdVisibleToAsync(new ApprovalTaskId(id), new UserId(userId));
        return detail is null ? Results.NotFound() : Results.Ok(ToContract(detail));
    }

    /// <summary>Lists every Pending task the CALLER may resolve (the validated token's subject, never a query parameter).</summary>
    private static async Task<IResult> GetPendingForAssigneeAsync(ClaimsPrincipal caller, IApprovalTaskQuery query)
    {
        if (!ApprovalsAuthenticationExtensions.TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var summaries = await query.GetPendingForAssigneeAsync(new UserId(userId));
        return Results.Ok(summaries.Select(s => new ApprovalTaskSummaryContract(s.ApprovalTaskId.Value, s.RunId.Value, s.NodeId, s.SlaDeadline, s.CreatedAt)).ToList());
    }

    /// <summary>Lists closed (Resolved or Cancelled) tasks the caller may see - the inbox's "resolved" view.</summary>
    private static async Task<IResult> GetClosedAsync(ClaimsPrincipal caller, IApprovalTaskQuery query, int limit = 50)
    {
        if (!ApprovalsAuthenticationExtensions.TryGetCallerId(caller, out var userId))
        {
            return Results.Unauthorized();
        }

        var details = await query.GetClosedVisibleToAsync(new UserId(userId), limit);
        return Results.Ok(details.Select(ToContract).ToList());
    }

    /// <summary>Closes a cancelled run's pending tasks. Service token only; the tenant comes from the token.</summary>
    private static async Task<IResult> CancelForRunAsync(CancelApprovalTasksForRunContract request, IApprovalTaskService service)
    {
        var closed = await service.CancelForRunAsync(new RunId(request.RunId));
        return Results.Ok(new CancelApprovalTasksForRunResultContract(closed));
    }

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
