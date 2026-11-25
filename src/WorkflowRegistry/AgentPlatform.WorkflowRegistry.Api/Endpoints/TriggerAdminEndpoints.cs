// File: TriggerAdminEndpoints.cs
// Studio's trigger management surface: list / create / change / enable-disable / delete the triggers of one
// workflow. Unlike the inbound webhook endpoint (WebhookEndpoints.cs, deliberately outside tenant
// resolution because its caller authenticates with the trigger's shared secret), these routes sit
// under /api/v1/workflows/{id}/triggers precisely so they ARE behind JWT authentication and
// TenantResolutionMiddleware: the tenant comes from the validated token's claim, and
// ITriggerAdminService turns a workflow of another tenant into a plain 404.
//
// Reads need workflows.view; create, change, enable/disable and delete need workflows.author (RequirePermission), and every
// route addresses a workflow, so the project-membership filter (RequireProjectAccess) applies to all of them.
//
// build-queue-consumer: a Queue trigger (type "Queue", queueId, maxConcurrency) is created here; the queue must be a queue of the workflow's own tenant and project
// (a missing, foreign or other-project queue is the same 404), and the limit is capped by the tenant's ceiling (400 above it). Delete is a soft delete and works for
// every trigger type. Every create, change, enable, disable and delete is audited through ITriggerAudit, granted and refused alike (ids only, never a secret). The applied change and
// its Granted row share ONE database transaction (ITriggerAdminService.RunAtomicallyAsync): a failed Granted write rolls the change back, so no change stands unaudited.
//
// The webhook shared secret is generated server-side and returned exactly once, in the create
// response body; it is never logged here and never retrievable again (only its hash is stored).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.MultiTenancy.Application.Interfaces;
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
        app.MapPost("/api/v1/workflows/{workflowId:guid}/triggers", CreateAsync).Audited(TriggerAuditEventTypes.Created).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapPut("/api/v1/workflows/{workflowId:guid}/triggers/{triggerId:guid}", UpdateAsync).Audited(TriggerAuditEventTypes.Updated).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapPut("/api/v1/workflows/{workflowId:guid}/triggers/{triggerId:guid}/enabled", SetEnabledAsync).Audited(TriggerAuditEventTypes.Enabled).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
        app.MapDelete("/api/v1/workflows/{workflowId:guid}/triggers/{triggerId:guid}", DeleteAsync).Audited(TriggerAuditEventTypes.Deleted).RequirePermission(RegistryPermissions.Author).RequireProjectAccess();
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

    /// <summary>Handles creating a cron, webhook or queue trigger. A webhook secret appears only in this response and cannot be read again.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Dispatch on the requested type; an unknown type is 400 (audited as a refusal).
    /// 2. Call the admin service; a bad value is 400, a missing workflow or an invalid queue target is 404 (the same 404 whatever the reason).
    /// 3. Apply and write the required Granted audit row inside ONE database transaction (RunAtomicallyAsync): if the Granted write fails the change is rolled back and the route answers 500; a refusal gets its (best effort) Denied row.
    /// </remarks>
    private static async Task<IResult> CreateAsync(
        Guid workflowId, CreateTriggerHttpRequest request, HttpContext http, ITriggerAdminService service, ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, CancellationToken ct)
    {
        var wf = new WorkflowId(workflowId);
        var isQueue = string.Equals(request.Type, "Queue", StringComparison.OrdinalIgnoreCase);
        var typeName = isQueue ? "Queue" : string.Equals(request.Type, "Cron", StringComparison.OrdinalIgnoreCase) ? "Cron" : string.Equals(request.Type, "Webhook", StringComparison.OrdinalIgnoreCase) ? "Webhook" : null;
        try
        {
            Func<CancellationToken, Task<CreatedTrigger>> apply;
            if (typeName == "Cron")
            {
                apply = token => service.CreateCronAsync(wf, request.CronExpression ?? string.Empty, token);
            }
            else if (typeName == "Webhook")
            {
                apply = token => service.CreateWebhookAsync(wf, token);
            }
            else if (typeName == "Queue")
            {
                if (request.QueueId is not { } queueId || queueId == Guid.Empty)
                {
                    await RefuseAsync(http, audit, tenant, projects, TriggerChange.Created, "INVALID", workflowId, null, typeName, request.QueueId, request.MaxConcurrency, ct).ConfigureAwait(false);
                    return Results.Problem(title: "A Queue trigger needs a queueId.", statusCode: StatusCodes.Status400BadRequest);
                }

                apply = token => service.CreateQueueAsync(wf, queueId, request.MaxConcurrency, token);
            }
            else
            {
                await RefuseAsync(http, audit, tenant, projects, TriggerChange.Created, "INVALID_TYPE", workflowId, null, null, null, null, ct).ConfigureAwait(false);
                return Results.Problem(title: "Trigger type must be 'Cron', 'Webhook' or 'Queue'.", statusCode: StatusCodes.Status400BadRequest);
            }

            // The change and its required Granted audit row stand or fall together (threat note QC20).
            var created = await service.RunAtomicallyAsync(async token =>
            {
                var made = await apply(token).ConfigureAwait(false);
                await GrantAsync(audit, tenant, projects, TriggerChange.Created, workflowId, made.Trigger, token).ConfigureAwait(false);
                return made;
            }, ct).ConfigureAwait(false);
            http.AuditFacts().Handled = true;
            return Results.Created(
                $"/api/v1/workflows/{workflowId}/triggers",
                new CreatedTriggerHttpResponse { Trigger = ToResponse(created.Trigger), WebhookSecret = created.WebhookSecret });
        }
        catch (ArgumentException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Created, ex is TriggerLimitAboveCeilingException ? "LIMIT_ABOVE_CEILING" : "INVALID", workflowId, null, typeName, request.QueueId, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (WorkflowNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Created, "WORKFLOW_NOT_FOUND", workflowId, null, typeName, request.QueueId, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (QueueTargetNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Created, "QUEUE_NOT_FOUND", workflowId, null, typeName, request.QueueId, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Handles changing a Queue trigger's concurrency limit.</summary>
    private static async Task<IResult> UpdateAsync(
        Guid workflowId, Guid triggerId, UpdateQueueTriggerHttpRequest request, HttpContext http, ITriggerAdminService service, ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, CancellationToken ct)
    {
        try
        {
            var updated = await service.RunAtomicallyAsync(async token =>
            {
                var changed = await service.UpdateQueueTriggerAsync(new WorkflowId(workflowId), new TriggerId(triggerId), request.MaxConcurrency, token).ConfigureAwait(false);
                if (changed is not null)
                {
                    await GrantAsync(audit, tenant, projects, TriggerChange.Updated, workflowId, changed, token).ConfigureAwait(false);
                }

                return changed;
            }, ct).ConfigureAwait(false);
            http.AuditFacts().Handled = updated is not null;
            if (updated is null)
            {
                await RefuseAsync(http, audit, tenant, projects, TriggerChange.Updated, "TRIGGER_NOT_FOUND", workflowId, triggerId, "Queue", null, request.MaxConcurrency, ct).ConfigureAwait(false);
                return Results.Problem(title: "No such queue trigger on this workflow.", statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Ok(ToResponse(updated));
        }
        catch (ArgumentException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Updated, ex is TriggerLimitAboveCeilingException ? "LIMIT_ABOVE_CEILING" : "INVALID", workflowId, triggerId, "Queue", null, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (WorkflowNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Updated, "WORKFLOW_NOT_FOUND", workflowId, triggerId, "Queue", null, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (QueueTargetNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Updated, "QUEUE_NOT_FOUND", workflowId, triggerId, "Queue", null, request.MaxConcurrency, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Handles enabling or disabling a trigger.</summary>
    private static async Task<IResult> SetEnabledAsync(
        Guid workflowId, Guid triggerId, SetTriggerEnabledHttpRequest request, HttpContext http, ITriggerAdminService service, ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, CancellationToken ct)
    {
        var change = request.Enabled ? TriggerChange.Enabled : TriggerChange.Disabled;
        try
        {
            var updated = await service.RunAtomicallyAsync(async token =>
            {
                var changed = await service.SetEnabledAsync(new WorkflowId(workflowId), new TriggerId(triggerId), request.Enabled, token).ConfigureAwait(false);
                if (changed is not null)
                {
                    await GrantAsync(audit, tenant, projects, change, workflowId, changed, token).ConfigureAwait(false);
                }

                return changed;
            }, ct).ConfigureAwait(false);
            http.AuditFacts().Handled = updated is not null;
            if (updated is null)
            {
                await RefuseAsync(http, audit, tenant, projects, change, "TRIGGER_NOT_FOUND", workflowId, triggerId, null, null, null, ct).ConfigureAwait(false);
                return Results.Problem(title: "No such trigger on this workflow.", statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Ok(ToResponse(updated));
        }
        catch (WorkflowNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, change, "WORKFLOW_NOT_FOUND", workflowId, triggerId, null, null, null, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
        catch (QueueTargetNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, change, "QUEUE_NOT_FOUND", workflowId, triggerId, "Queue", null, null, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Handles deleting a trigger (soft delete; every trigger type).</summary>
    private static async Task<IResult> DeleteAsync(
        Guid workflowId, Guid triggerId, HttpContext http, ITriggerAdminService service, ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, CancellationToken ct)
    {
        try
        {
            var deleted = await service.RunAtomicallyAsync(async token =>
            {
                var removed = await service.DeleteAsync(new WorkflowId(workflowId), new TriggerId(triggerId), token).ConfigureAwait(false);
                if (removed is not null)
                {
                    await GrantAsync(audit, tenant, projects, TriggerChange.Deleted, workflowId, removed, token).ConfigureAwait(false);
                }

                return removed;
            }, ct).ConfigureAwait(false);
            http.AuditFacts().Handled = deleted is not null;
            if (deleted is null)
            {
                await RefuseAsync(http, audit, tenant, projects, TriggerChange.Deleted, "TRIGGER_NOT_FOUND", workflowId, triggerId, null, null, null, ct).ConfigureAwait(false);
                return Results.Problem(title: "No such trigger on this workflow.", statusCode: StatusCodes.Status404NotFound);
            }

            return Results.NoContent();
        }
        catch (WorkflowNotFoundException ex)
        {
            await RefuseAsync(http, audit, tenant, projects, TriggerChange.Deleted, "WORKFLOW_NOT_FOUND", workflowId, triggerId, null, null, null, ct).ConfigureAwait(false);
            return Results.Problem(title: ex.Message, statusCode: StatusCodes.Status404NotFound);
        }
    }

    /// <summary>Audits an applied change. Ids and the queue settings only; never a secret.</summary>
    private static async Task GrantAsync(ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, TriggerChange change, Guid workflowId, TriggerSummary trigger, CancellationToken ct)
    {
        var project = await projects.OfWorkflowAsync(new WorkflowId(workflowId), ct).ConfigureAwait(false);
        await audit.RecordAsync(
            new TriggerAuditRecord(change, true, null, tenant.Current.Value, workflowId, project.ProjectId, trigger.TriggerId, trigger.TriggerType, trigger.QueueId, trigger.MaxConcurrency),
            ct).ConfigureAwait(false);
    }

    /// <summary>Audits a refused change with a fixed reason code.</summary>
    private static async Task RefuseAsync(
        HttpContext http, ITriggerAudit audit, ITenantContextAccessor tenant, IWorkflowProjectLookup projects, TriggerChange change, string reason, Guid workflowId, Guid? triggerId, string? triggerType, Guid? queueId, int? maxConcurrency, CancellationToken ct)
    {
        var project = await projects.OfWorkflowAsync(new WorkflowId(workflowId), ct).ConfigureAwait(false);
        await audit.RecordAsync(
            new TriggerAuditRecord(change, false, reason, tenant.Current.Value, workflowId, project.ProjectId, triggerId, triggerType, queueId, maxConcurrency),
            ct).ConfigureAwait(false);
        http.AuditFacts().Handled = true;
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
        QueueId = t.QueueId,
        MaxConcurrency = t.MaxConcurrency,
    };
}
