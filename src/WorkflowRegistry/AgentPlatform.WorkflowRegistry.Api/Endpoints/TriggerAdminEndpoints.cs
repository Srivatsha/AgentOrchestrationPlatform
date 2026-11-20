// File: TriggerAdminEndpoints.cs
// Studio's trigger management surface: list / create / enable-disable the triggers of one
// workflow. Unlike the inbound webhook endpoint (WebhookEndpoints.cs, deliberately outside tenant
// resolution because its caller authenticates with the trigger's shared secret), these routes sit
// under /api/v1/workflows/{id}/triggers precisely so they ARE behind JWT authentication and
// TenantResolutionMiddleware: the tenant comes from the validated token's claim, and
// ITriggerAdminService turns a workflow of another tenant into a plain 404.
//
// Reads need workflows.view; create and enable/disable need workflows.author (RequirePermission).
//
// The webhook shared secret is generated server-side and returned exactly once, in the create
// response body; it is never logged here and never retrievable again (only its hash is stored).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WorkflowRegistry.Api.Audit;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the trigger management endpoints.</summary>
public static class TriggerAdminEndpoints
{
    /// <summary>Registers the endpoints against the application's route builder.</summary>
    /// <param name="app">The application to map endpoints onto.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapTriggerAdminEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/workflows/{workflowId:guid}/triggers", ListAsync).RequirePermission(RegistryPermissions.View).RequireProjectAccess();
        app.MapPost("/api/v1/workflows/{workflowId:guid}/triggers", CreateAsync).Audited(RegistryAuditEventTypes.TriggerCreated).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapPut("/api/v1/workflows/{workflowId:guid}/triggers/{triggerId:guid}/enabled", SetEnabledAsync).Audited(RegistryAuditEventTypes.TriggerEnabledChanged).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        return app;
    }

    /// <summary>Handles listing a workflow's triggers. Never returns a secret or its hash.</summary>
    private static async Task<IResult> ListAsync(Guid workflowId, ITriggerAdminService service, CancellationToken ct)
    {
        try
        {
            var triggers = await service.ListAsync(new WorkflowId(workflowId), ct).ConfigureAwait(false);
            return Results.Ok(triggers.Select(ToResponse));
        }
        catch (WorkflowNotFoundException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Handles creating a cron or webhook trigger. A webhook secret appears only in this response and cannot be read again.</summary>
    /// <param name="workflowId">The workflow, from the route.</param>
    /// <param name="request">The trigger type and cron expression.</param>
    /// <param name="http">The request (its audit facts: the created trigger id, never the secret).</param>
    /// <param name="service">The trigger administration service.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>201 with the trigger (and the one-time webhook secret); 400 for a bad type or expression; 404 for an unknown workflow.</returns>
    /// <remarks>Steps: create the cron or webhook trigger; record the new trigger id for workflows.trigger.created (the response nests it, so the audit
    /// builder cannot find it on its own); answer 201.</remarks>
    private static async Task<IResult> CreateAsync(Guid workflowId, CreateTriggerHttpRequest request, HttpContext http, ITriggerAdminService service, CancellationToken ct)
    {
        try
        {
            CreatedTrigger created;
            if (string.Equals(request.Type, "Cron", StringComparison.OrdinalIgnoreCase))
            {
                created = await service.CreateCronAsync(new WorkflowId(workflowId), request.CronExpression ?? string.Empty, ct).ConfigureAwait(false);
            }
            else if (string.Equals(request.Type, "Webhook", StringComparison.OrdinalIgnoreCase))
            {
                created = await service.CreateWebhookAsync(new WorkflowId(workflowId), ct).ConfigureAwait(false);
            }
            else
            {
                return Results.Problem(title: "Trigger type must be 'Cron' or 'Webhook'.", statusCode: StatusCodes.Status400BadRequest);
            }

            http.AuditFacts().Set("triggerId", created.Trigger.TriggerId);
            return Results.Created(
                $"/api/v1/workflows/{workflowId}/triggers",
                new CreatedTriggerHttpResponse { Trigger = ToResponse(created.Trigger), WebhookSecret = created.WebhookSecret });
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (WorkflowNotFoundException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Handles enabling or disabling a trigger.</summary>
    private static async Task<IResult> SetEnabledAsync(Guid workflowId, Guid triggerId, SetTriggerEnabledHttpRequest request, ITriggerAdminService service, CancellationToken ct)
    {
        try
        {
            var updated = await service.SetEnabledAsync(new WorkflowId(workflowId), new TriggerId(triggerId), request.Enabled, ct).ConfigureAwait(false);
            return updated is null
                ? Results.Problem(title: "No such trigger on this workflow.", statusCode: StatusCodes.Status404NotFound)
                : Results.Ok(ToResponse(updated));
        }
        catch (WorkflowNotFoundException ex)
        {
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Maps a trigger to its response. An explicit field list, so a new secret-bearing field can never leak by default.</summary>
    private static TriggerHttpResponse ToResponse(TriggerSummary t) => new()
    {
        TriggerId = t.TriggerId,
        WorkflowId = t.WorkflowId,
        TriggerType = t.TriggerType,
        IsEnabled = t.IsEnabled,
        CronExpression = t.CronExpression,
        NextFireUtc = t.NextFireUtc,
        LastFiredUtc = t.LastFiredUtc,
    };
}
