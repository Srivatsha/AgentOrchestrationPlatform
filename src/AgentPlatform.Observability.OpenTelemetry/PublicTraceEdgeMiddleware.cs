// File: PublicTraceEdgeMiddleware.cs
// The trace edge of the Platform API (security controls T1 and T3). A browser or any outside caller can send a
// "traceparent" header. If the platform adopted it, the caller could (a) force 100% export by sending flag 01, and
// (b) choose the run's trace id, so one tenant could splice spans into another tenant's trace by guessing its id.
// This middleware therefore treats every route as PUBLIC except the internal service-to-service prefix: for a public
// request with a remote parent it silences the hosting span (which carries the caller's trace id and sampled flag),
// starts a NEW ROOT request span on the platform source (so the platform's own sampler decides, and the trace id is
// the platform's), and records the caller's context only as an ActivityLink for correlation. On /internal/v1 (the Runner
// calling the Platform API) the parent is honoured ONLY when the caller proves to be a platform service: the host passes a
// predicate (run after authentication of that one request) and without it, or when it says no, an anonymous or user caller
// is treated like any public one (new root plus link), so nobody can force sampling or splice spans there either. It also removes the inbound "baggage"
// and "tracestate" headers before anything can read them. Only System.Diagnostics and ASP.NET Core types are used.

using System.Diagnostics;
using AgentPlatform.Observability.Application.Telemetry;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Re-roots the trace of public requests and drops inbound baggage and tracestate.</summary>
public sealed class PublicTraceEdgeMiddleware
{
    /// <summary>The path prefix whose callers are platform services and may continue a trace.</summary>
    public const string InternalPrefix = "/internal/v1";

    /// <summary>The custom-property key marking a hosting span that was silenced because its parent came from an untrusted caller.</summary>
    public const string SuppressedKey = "platform.edge.suppressed";

    private readonly RequestDelegate _next;
    private readonly Func<HttpContext, Task<bool>> _isTrustedService;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next delegate in the pipeline.</param>
    /// <param name="isTrustedService">Decides, for a request under /internal/v1 that carries a remote parent, whether the caller is an authenticated platform service. Null means never.</param>
    public PublicTraceEdgeMiddleware(RequestDelegate next, Func<HttpContext, Task<bool>>? isTrustedService = null)
    {
        _next = next;
        _isTrustedService = isTrustedService ?? (_ => Task.FromResult(false));
    }

    /// <summary>
    /// Handles one request.
    /// </summary>
    /// <param name="context">The request context.</param>
    /// <returns>A task that completes when the rest of the pipeline has run.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Remove the inbound baggage and tracestate headers (never read by the platform).
    /// 2. Continue normally when there is no server span or no remote parent, or when the path is under /internal/v1 AND the
    ///    host's predicate confirms an authenticated service caller (a throwing predicate counts as "no").
    /// 3. Otherwise remember the caller's context, silence the hosting span (clear its Recorded flag and mark it so
    ///    the error-promoting processor leaves it alone), and clear the ambient activity.
    /// 4. Start a new root request span with an ActivityLink to the caller's context, run the pipeline, then record
    ///    method, route and status on it (5xx and exceptions are Error; 4xx are not) and restore the hosting span.
    /// </remarks>
    public async Task InvokeAsync(HttpContext context)
    {
        context.Request.Headers.Remove("baggage");
        context.Request.Headers.Remove("tracestate");

        var hosting = Activity.Current;
        if (hosting is null || hosting.Kind != ActivityKind.Server || !hosting.HasRemoteParent || hosting.ParentSpanId == default
            || (context.Request.Path.StartsWithSegments(InternalPrefix, StringComparison.OrdinalIgnoreCase) && await IsTrustedAsync(context).ConfigureAwait(false)))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var supplied = new ActivityContext(hosting.TraceId, hosting.ParentSpanId, hosting.ActivityTraceFlags, traceState: null, isRemote: true);
        hosting.IsAllDataRequested = false;
        hosting.ActivityTraceFlags = ActivityTraceFlags.None;
        hosting.SetCustomProperty(SuppressedKey, true);

        Activity.Current = null;
        using var root = PlatformTelemetry.Source.StartActivity(
            TelemetryNames.PublicRequestActivity,
            ActivityKind.Server,
            default(ActivityContext),
            tags: null,
            links: new[] { new ActivityLink(supplied) });
        try
        {
            await _next(context).ConfigureAwait(false);
            Finish(root, context);
        }
        catch (Exception ex)
        {
            root?.SetTag(TelemetryAttributeNames.ErrorType, ex.GetType().FullName);
            root?.SetStatus(ActivityStatusCode.Error);
            Finish(root, context);
            throw;
        }
        finally
        {
            root?.Stop();
            Activity.Current = hosting;
        }
    }

    /// <summary>Runs the host's trusted-service predicate, treating a failure as untrusted.</summary>
    /// <param name="context">The request context.</param>
    /// <returns>True only when the predicate returned true.</returns>
    private async Task<bool> IsTrustedAsync(HttpContext context)
    {
        try
        {
            return await _isTrustedService(context).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Records the request's method, route and status code on the new root span.
    /// </summary>
    /// <param name="root">The root span, or null when nothing listens.</param>
    /// <param name="context">The request context.</param>
    /// <remarks>
    /// Steps:
    /// 1. Tag method, matched route template (never the raw path, which can hold ids) and status code.
    /// 2. Mark the span Error only for a 5xx status: a 401 or 404 is a normal outcome and must not flood the error-promoting processor (T11).
    /// </remarks>
    private static void Finish(Activity? root, HttpContext context)
    {
        if (root is null)
        {
            return;
        }

        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        root.SetTag(TelemetryAttributeNames.HttpRequestMethod, context.Request.Method);
        root.SetTag(TelemetryAttributeNames.HttpRoute, route);
        root.SetTag(TelemetryAttributeNames.HttpResponseStatusCode, context.Response.StatusCode);
        root.DisplayName = route is null ? context.Request.Method : $"{context.Request.Method} {route}";
        if (context.Response.StatusCode >= 500)
        {
            root.SetStatus(ActivityStatusCode.Error);
        }
    }
}

/// <summary>Pipeline registration for <see cref="PublicTraceEdgeMiddleware"/>.</summary>
public static class PublicTraceEdgeApplicationBuilderExtensions
{
    /// <summary>
    /// Adds the public trace edge. Call it first in the Platform API's pipeline, before CORS and authentication.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <param name="isTrustedService">Optional: true when the request (under /internal/v1) comes from an authenticated platform service, so its trace parent may be continued. Without it no caller is trusted.</param>
    /// <returns><paramref name="app"/>, for chaining.</returns>
    public static IApplicationBuilder UsePublicTraceEdge(this IApplicationBuilder app, Func<HttpContext, Task<bool>>? isTrustedService = null) =>
        app.UseMiddleware<PublicTraceEdgeMiddleware>(isTrustedService!);
}
