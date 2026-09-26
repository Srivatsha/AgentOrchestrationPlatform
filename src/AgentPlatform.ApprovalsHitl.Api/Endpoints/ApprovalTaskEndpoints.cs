// File: ApprovalTaskEndpoints.cs
// The thin wire-level surface over IApprovalTaskService/IApprovalTaskQuery - every handler maps a
// wire contract to/from an Application model and back, per the Project structure convention
// ("a Domain entity is never serialized directly over the wire"). Exception-to-status-code mapping
// lives here (the one place HTTP semantics belong), not in the Application layer, which stays
// transport-agnostic.

namespace AgentPlatform.ApprovalsHitl.Api.Endpoints;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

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

        group.MapPost("/", CreateAsync);
        group.MapPost("/{id:guid}/resolve", ResolveAsync);
        group.MapGet("/{id:guid}", GetByIdAsync);
        group.MapGet("/pending", GetPendingForAssigneeAsync);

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
    private static async Task<IResult> ResolveAsync(Guid id, ResolveApprovalTaskContract request, IApprovalTaskService service)
    {
        try
        {
            var decision = Enum.Parse<ApprovalDecision>(request.Decision, ignoreCase: true);
            await service.ResolveAsync(new ApprovalTaskId(id), decision, new UserId(request.ResolverUserId), request.Comment);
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

    /// <summary>Reads one task's full detail.</summary>
    private static async Task<IResult> GetByIdAsync(Guid id, IApprovalTaskQuery query)
    {
        var detail = await query.GetByIdAsync(new ApprovalTaskId(id));
        return detail is null ? Results.NotFound() : Results.Ok(detail);
    }

    /// <summary>Lists every Pending task assignable to the given user - the Console's task inbox endpoint.</summary>
    private static async Task<IResult> GetPendingForAssigneeAsync(Guid userId, IApprovalTaskQuery query)
    {
        var summaries = await query.GetPendingForAssigneeAsync(new UserId(userId));
        return Results.Ok(summaries);
    }
}
