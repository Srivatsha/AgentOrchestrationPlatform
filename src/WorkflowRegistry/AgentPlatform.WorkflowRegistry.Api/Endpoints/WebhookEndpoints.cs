// File: WebhookEndpoints.cs
// The inbound webhook trigger endpoint. Deliberately mapped OUTSIDE TenantResolutionMiddleware
// (see Program.cs's UseWhen branch) - a webhook caller authenticates via the trigger's own shared
// secret, not a tenant claim, and this component's own Security checklist requires that
// authentication happen before the payload is evaluated at all, which ITriggerScheduler.
// FireWebhookTriggerAsync -> WebhookTrigger.EvaluateAsync already enforces. This endpoint's own
// job is limited to reading the request (headers, route, body) and mapping the result to an HTTP
// status - it makes no authentication decision of its own.
// Audit (build-platform-audit): workflows.trigger.webhook-fired. A refused call is an anonymous record, queued and coalesced off the request thread
// (PA-F01); once the secret is proven the record carries the trigger's tenant and workflow, derived server-side (PA-F10).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WorkflowRegistry.Api.Audit;
using AgentPlatform.WorkflowRegistry.Api.Contracts;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Api.Endpoints;

/// <summary>Maps the inbound webhook trigger endpoint.</summary>
public static class WebhookEndpoints
{
    /// <summary>The header a webhook caller supplies its shared secret in.</summary>
    public const string SharedSecretHeaderName = "X-Webhook-Secret";

    /// <summary>The optional header a webhook caller supplies an idempotency key in.</summary>
    public const string IdempotencyKeyHeaderName = "X-Idempotency-Key";

    /// <summary>
    /// Registers this endpoint against the application's route builder.
    /// </summary>
    /// <param name="app">The application to map the endpoint onto.</param>
    /// <returns>The same <paramref name="app"/>, for chaining.</returns>
    public static IEndpointRouteBuilder MapWebhookEndpoints(this IEndpointRouteBuilder app)
    {
        // Explicitly anonymous: the caller authenticates with the trigger's shared secret, not a bearer token.
        app.MapPost("/api/v1/triggers/{triggerId:guid}/webhook", FireWebhookAsync).Audited(RegistryAuditEventTypes.WebhookFired).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// Handles <c>POST /api/v1/triggers/{triggerId}/webhook</c>.
    /// </summary>
    /// <param name="triggerId">The trigger being invoked, from the route.</param>
    /// <param name="httpContext">Used to read the shared-secret/idempotency headers and raw body.</param>
    /// <param name="scheduler">The injected <see cref="ITriggerScheduler"/>.</param>
    /// <returns>200 with <see cref="WebhookHttpResponse"/> when the call authenticated and either
    /// started a run or repeated one that already started (a duplicate idempotency key, reported
    /// with <c>fired</c> false); 502 when it authenticated but no run could be started, which is
    /// safe to retry with the same key; 401 when authentication failed. The 401 body is deliberately
    /// generic - see this file's header on never revealing why.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the shared secret and optional idempotency key from headers, and the raw body as
    ///    the payload.
    /// 2. Call ITriggerScheduler.FireWebhookTriggerAsync - authentication happens inside this
    ///    call, not here.
    /// 3. Map a faulted TriggerResult to 401 (this is also what a not-found/disabled trigger maps
    ///    to, per FireWebhookTriggerAsync's own doc comment on not distinguishing the two); map a
    ///    failed run start to 502 (the caller already proved the secret, so saying so reveals
    ///    nothing); map a successful result (fired or a suppressed duplicate) to 200.
    /// </remarks>
    private static async Task<IResult> FireWebhookAsync(Guid triggerId, HttpContext httpContext, ITriggerScheduler scheduler, ITriggerDefinitionRepository triggers, IWorkflowTenantLookup tenants)
    {
        var providedSecret = httpContext.Request.Headers[SharedSecretHeaderName].FirstOrDefault();
        var idempotencyKey = httpContext.Request.Headers[IdempotencyKeyHeaderName].FirstOrDefault();

        using var reader = new StreamReader(httpContext.Request.Body);
        var payload = await reader.ReadToEndAsync().ConfigureAwait(false);

        var result = await scheduler.FireWebhookTriggerAsync(
            new TriggerId(triggerId), providedSecret, idempotencyKey, payload, httpContext.RequestAborted).ConfigureAwait(false);

        if (result.Faulted)
        {
            return Results.Unauthorized();
        }

        await NoteProvenTenantAsync(httpContext, triggerId, triggers, tenants).ConfigureAwait(false);

        if (result.RunStartFailed)
        {
            return Results.Problem(title: "The trigger was accepted but no run could be started. Retry with the same idempotency key.", statusCode: StatusCodes.Status502BadGateway);
        }

        return Results.Ok(new WebhookHttpResponse { Fired = result.ShouldFire });
    }

    /// <summary>
    /// Gives the audit record of a webhook call whose shared secret was PROVEN the trigger's tenant and workflow (build-platform-audit PA-F10), so a tenant
    /// Admin sees the fires of their own triggers. Never runs for a refused call (the caller proved nothing, the row stays tenant-less and is coalesced).
    /// </summary>
    /// <param name="httpContext">The request (its audit facts).</param>
    /// <param name="triggerId">The trigger the secret was proven for.</param>
    /// <param name="triggers">Reads the trigger definition (its workflow).</param>
    /// <param name="tenants">Resolves the workflow's owning tenant.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the trigger definition; read its workflow's tenant (both derived server-side, never from the request).
    /// 2. Set the "tenantId" and "workflowId" facts the audit builder turns into the event's tenant and workflow columns.
    /// 3. A lookup failure only leaves the facts unset (the record is still written, without the tenant); the webhook answer never changes.
    /// </remarks>
    private static async Task NoteProvenTenantAsync(HttpContext httpContext, Guid triggerId, ITriggerDefinitionRepository triggers, IWorkflowTenantLookup tenants)
    {
        try
        {
            var definition = await triggers.GetByIdAsync(new TriggerId(triggerId), httpContext.RequestAborted).ConfigureAwait(false);
            if (definition is null)
            {
                return;
            }

            var tenantId = await tenants.GetTenantIdAsync(definition.WorkflowId.Value, httpContext.RequestAborted).ConfigureAwait(false);
            if (tenantId is { } tenant)
            {
                httpContext.AuditFacts().Set("tenantId", tenant).Set("workflowId", definition.WorkflowId.Value);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The tenant is a visibility convenience on the audit row; the answer to the caller never depends on it.
        }
    }
}
