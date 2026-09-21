// File: WebhookEndpoints.cs
// The inbound webhook trigger endpoint. Deliberately mapped OUTSIDE TenantResolutionMiddleware
// (see Program.cs's UseWhen branch) - a webhook caller authenticates via the trigger's own shared
// secret, not a tenant claim, and this component's own Security checklist requires that
// authentication happen before the payload is evaluated at all, which ITriggerScheduler.
// FireWebhookTriggerAsync -> WebhookTrigger.EvaluateAsync already enforces. This endpoint's own
// job is limited to reading the request (headers, route, body) and mapping the result to an HTTP
// status - it makes no authentication decision of its own.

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
        app.MapPost("/api/v1/triggers/{triggerId:guid}/webhook", FireWebhookAsync);
        return app;
    }

    /// <summary>
    /// Handles <c>POST /api/v1/triggers/{triggerId}/webhook</c>.
    /// </summary>
    /// <param name="triggerId">The trigger being invoked, from the route.</param>
    /// <param name="httpContext">Used to read the shared-secret/idempotency headers and raw body.</param>
    /// <param name="scheduler">The injected <see cref="ITriggerScheduler"/>.</param>
    /// <returns>200 with <see cref="WebhookHttpResponse"/> when the call authenticated (whether
    /// or not it actually started a new run - a duplicate idempotency key is still a 200, not an
    /// error); 401 when authentication failed. The 401 body is deliberately generic - see this
    /// file's header on never revealing why.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the shared secret and optional idempotency key from headers, and the raw body as
    ///    the payload.
    /// 2. Call ITriggerScheduler.FireWebhookTriggerAsync - authentication happens inside this
    ///    call, not here.
    /// 3. Map a faulted TriggerResult to 401 (this is also what a not-found/disabled trigger maps
    ///    to, per FireWebhookTriggerAsync's own doc comment on not distinguishing the two); map a
    ///    successful result (fired or a suppressed duplicate) to 200.
    /// </remarks>
    private static async Task<IResult> FireWebhookAsync(Guid triggerId, HttpContext httpContext, ITriggerScheduler scheduler)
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

        return Results.Ok(new WebhookHttpResponse { Fired = result.ShouldFire });
    }
}
