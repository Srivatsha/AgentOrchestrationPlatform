// File: EndpointAudit.cs
// The audited-endpoint pipeline of the platform-wide audit (build-platform-audit; threat note docs/architecture/threat-models/platform-audit.md, T1 to T5).
//
// Declaring:
//   [Audited("event.type")]            on a controller action, or .Audited("event.type") on a minimal-API route: the endpoint is security-sensitive and
//                                      writes that event for success AND refusal. Optional: Variant (a fixed word recorded in the "variant" attribute when
//                                      the event declares it) and IdAttribute (the declared attribute the route's {id} fills).
//   [NotAudited("reason")]             on every other mutating endpoint, with the reason (the architecture test lists them).
// Writing (one record per request, granted or denied):
//   1. A capture filter (MVC global action filter / minimal-API endpoint filter) marks the endpoint as REACHED (authorization passed), keeps the action
//      arguments and the action result, and turns an AuditWriteException from a required write into 503 (nothing applied).
//   2. The action may add facts through HttpContext.AuditFacts() (created ids, a domain reason code such as LAST_PROJECT_OWNER) and, for a REQUIRED
//      (fail-closed) action, calls IEndpointAudit.RequireAsync BEFORE its effect: the Granted record is written first; if it cannot be written the action
//      fails with 503 and applies nothing; if the action is then refused, a second record (Denied or Error) follows under the same ids (WA-F12).
//   3. RequestAuditMiddleware writes the declared event after the endpoint completed: outcome from the final status (2xx/3xx Granted, 4xx Denied, 5xx Error),
//      reason from the action's facts, else the machine-readable problem code, else the status. Typed columns (ProjectId, WorkflowId, WorkflowVersionId,
//      RunId) and the event's DECLARED attributes are filled from the action's facts, then route values, then the action arguments, then the result value.
//      Only ids (GUID), integers, flags and enum names are taken from arguments and results, never free text; a route string is taken only when it is an
//      identifier-safe token; a declared "...Sha256" attribute is the SHA-256 of the route value of that name (for example an asset name).
//      When a component adapter already wrote the declared event type in this request (the tracking writer saw it), nothing more is written.
//   4. Every 401 and 403 that did not come from a reached audited endpoint is audited as access.authentication.failed or access.authorization.denied,
//      coalesced per (source group, status, reason, route, principal) and written by the deferred background queue, so the request thread never takes the
//      chain lock for an unauthenticated caller (T2). Reasons are stashed by the authentication events and the authorization handler.
//   5. An [Audited] endpoint that completed WITHOUT being reached by the capture filter (metadata added without the filter, a misconfigured route) writes
//      platform.request.unaudited and logs an Error, so a forgotten audit is visible, not silent (T1).
//   6. The first authenticated user request of each token id writes access.session.first-seen once (deferred, best effort; section 5 of the threat note).
// Review cycle 1 (threat note section 8):
//   PA-F01  a declared record whose caller is Anonymous is never written on the request thread: it goes through IAuditDeferredQueue, keyed by source
//           group, event type, outcome, reason and route template (coalesced, under the anonymous global cap).
//   PA-F02  when no endpoint matched, the route attribute, the coalescing key and CalledEndpoint carry the fixed marker "[unmatched]", never path text.
//   PA-F03  a Required endpoint that succeeded without RequireAuditAsync logs an Error and writes its record with reason REQUIRED_NOT_PREWRITTEN.
//   PA-F06  BadHttpRequestException is mapped to its status; an unreached declared endpoint that answered 4xx writes its declared event as Denied; the
//           unaudited fallback stays for unreached 2xx and 5xx only.
//   PA-F07  only parameters bound from the route, query, body or form are harvested, never injected services or special parameters.
//   PA-F08  text facts pass the same identifier-safe check and secret guard as route text ("invalid" otherwise).
//   PA-F10  a "tenantId" fact set by the action (never a route or body value) becomes the event's tenant (a proven webhook fire).
//   PA-F12  a failed required write queues a deferred Error row with reason AUDIT_WRITE_FAILED (best effort).
// Never recorded: request or response bodies, free text, names, query strings, tokens, secrets. The caller context is the ambient HTTP one (T4).

using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Audit.AspNetCore;

/// <summary>Metadata of an audited endpoint.</summary>
public interface IAuditedEndpointMetadata
{
    /// <summary>Gets the event type the endpoint writes.</summary>
    string EventType { get; }

    /// <summary>Gets the fixed word recorded in the "variant" attribute (when the event declares it), or null.</summary>
    string? Variant { get; }

    /// <summary>Gets the declared attribute the route's {id} value fills, or null.</summary>
    string? IdAttribute { get; }

    /// <summary>Gets whether the action writes its record BEFORE its effect and fails closed (the action calls IEndpointAudit.RequireAsync; a success without it is recorded with reason REQUIRED_NOT_PREWRITTEN and logged as an Error, PA-F03).</summary>
    bool Required { get; }
}

/// <summary>Metadata of a mutating endpoint that is deliberately not audited, with the reason.</summary>
public interface INotAuditedEndpointMetadata
{
    /// <summary>Gets why the endpoint is not audited.</summary>
    string Reason { get; }
}

/// <summary>Declares a security-sensitive endpoint and the audit event type it writes.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class AuditedAttribute : Attribute, IAuditedEndpointMetadata
{
    /// <summary>Creates the declaration.</summary>
    /// <param name="eventType">The registered event type.</param>
    public AuditedAttribute(string eventType)
    {
        EventType = eventType;
    }

    /// <inheritdoc/>
    public string EventType { get; }

    /// <inheritdoc/>
    public string? Variant { get; set; }

    /// <inheritdoc/>
    public string? IdAttribute { get; set; }

    /// <inheritdoc/>
    public bool Required { get; set; }
}

/// <summary>Declares a mutating endpoint that is deliberately not audited.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false)]
public sealed class NotAuditedAttribute : Attribute, INotAuditedEndpointMetadata
{
    /// <summary>Creates the declaration.</summary>
    /// <param name="reason">Why the endpoint is not audited (required, non-empty).</param>
    public NotAuditedAttribute(string reason)
    {
        Reason = reason;
    }

    /// <inheritdoc/>
    public string Reason { get; }
}

/// <summary>HttpContext.Items keys of the request audit.</summary>
public static class RequestAuditItems
{
    /// <summary>The request's <see cref="EndpointAuditFacts"/>.</summary>
    public const string Facts = "audit.request.facts";

    /// <summary>The set of event types the request appended (filled by the tracking writer).</summary>
    public const string Appended = "audit.request.appended";

    /// <summary>The access failure reason (a fixed code) stashed by authentication or authorization.</summary>
    public const string AccessReason = "audit.access.reason";

    /// <summary>The permission code an authorization refusal was about.</summary>
    public const string AccessPermission = "audit.access.permission";

    /// <summary>The principal kind a route required when the caller was of the other kind.</summary>
    public const string AccessRequiredKind = "audit.access.required_kind";
}

/// <summary>The facts an audited request collects for its record.</summary>
public sealed class EndpointAuditFacts
{
    internal readonly List<KeyValuePair<string?, object?>> Arguments = new();
    internal readonly HashSet<string> Withheld = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the facts the action set (typed column names projectId, workflowId, workflowVersionId, runId, or declared attribute names).</summary>
    public Dictionary<string, object?> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets or sets the reason code the action chose (wins over the problem code and the status).</summary>
    public string? ReasonCode { get; set; }

    /// <summary>Gets a value indicating whether the capture filter reached the endpoint (authorization passed).</summary>
    public bool Reached { get; internal set; }

    /// <summary>Gets a value indicating whether the Granted record was written before the effect (a required action).</summary>
    public bool PreWritten { get; internal set; }

    /// <summary>Gets a value indicating whether a required write failed (the action answered 503).</summary>
    public bool AuditFailed { get; internal set; }

    /// <summary>Gets or sets a value indicating whether the action wrote every record itself (the middleware writes nothing more).</summary>
    public bool Handled { get; set; }

    /// <summary>Gets the action result value (for created ids and the problem code).</summary>
    internal object? ResultValue { get; set; }

    /// <summary>Sets one fact.</summary>
    /// <param name="name">A typed column name or a declared attribute name.</param>
    /// <param name="value">An id, integer, flag or fixed code (never free text).</param>
    /// <returns>The same facts.</returns>
    public EndpointAuditFacts Set(string name, object? value)
    {
        Values[name] = value;
        return this;
    }

    /// <summary>Keeps typed columns or attributes EMPTY whatever the route, arguments or result hold (PA-F07: an export filter must not make the export
    /// look like a project or run event).</summary>
    /// <param name="names">Typed column names (projectId, workflowId, workflowVersionId, runId) or declared attribute names.</param>
    /// <returns>The same facts.</returns>
    public EndpointAuditFacts Withhold(params string[] names)
    {
        foreach (var name in names)
        {
            Withheld.Add(name);
        }

        return this;
    }

    /// <summary>Records a domain refusal reason (for example MAKER_CHECKER).</summary>
    /// <param name="reasonCode">The fixed reason code.</param>
    /// <returns>The same facts.</returns>
    public EndpointAuditFacts Deny(string reasonCode)
    {
        ReasonCode = reasonCode;
        return this;
    }

    /// <summary>Keeps the action arguments (named for controllers, unnamed for minimal APIs).</summary>
    /// <param name="arguments">The arguments.</param>
    internal void CaptureArguments(IEnumerable<KeyValuePair<string?, object?>> arguments)
    {
        Arguments.Clear();
        Arguments.AddRange(arguments);
    }
}

/// <summary>Access to the request's audit facts.</summary>
public static class EndpointAuditHttpExtensions
{
    /// <summary>Gets (creating on first use) the request's audit facts.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The facts.</returns>
    public static EndpointAuditFacts AuditFacts(this HttpContext http)
    {
        if (http.Items.TryGetValue(RequestAuditItems.Facts, out var existing) && existing is EndpointAuditFacts facts)
        {
            return facts;
        }

        facts = new EndpointAuditFacts();
        http.Items[RequestAuditItems.Facts] = facts;
        return facts;
    }

    /// <summary>Gets the request's audit facts when any were created.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The facts, or null.</returns>
    public static EndpointAuditFacts? PeekAuditFacts(this HttpContext http) =>
        http.Items.TryGetValue(RequestAuditItems.Facts, out var existing) ? existing as EndpointAuditFacts : null;

    /// <summary>Stashes an access failure reason for the 401/403 audit row (authentication events and authorization handlers call it).</summary>
    /// <param name="http">The request.</param>
    /// <param name="reason">The fixed reason code.</param>
    /// <param name="permission">The permission the refusal was about, if any.</param>
    /// <param name="requiredKind">The principal kind the route required, if the caller was of the other kind.</param>
    public static void StashAccessFailure(this HttpContext http, string reason, string? permission = null, string? requiredKind = null)
    {
        http.Items[RequestAuditItems.AccessReason] = reason;
        if (permission is not null)
        {
            http.Items[RequestAuditItems.AccessPermission] = permission;
        }

        if (requiredKind is not null)
        {
            http.Items[RequestAuditItems.AccessRequiredKind] = requiredKind;
        }
    }

    /// <summary>Writes the current [Audited] endpoint's record as Granted BEFORE the action's effect (a required, fail-closed action).</summary>
    /// <param name="http">The request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes once the record is committed.</returns>
    /// <exception cref="AuditWriteException">The record could not be written; let it propagate (the capture filter answers 503 and nothing is applied).</exception>
    public static Task RequireAuditAsync(this HttpContext http, CancellationToken cancellationToken = default) =>
        http.RequestServices.GetRequiredService<IEndpointAudit>().RequireAsync(cancellationToken);

    /// <summary>The lower-case SHA-256 hex digest of a text (for "...Sha256" attributes; for example an asset name, never a secret).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The digest.</returns>
    public static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Gets whether the request appended an event of the given type (through the tracking writer).</summary>
    /// <param name="http">The request.</param>
    /// <param name="eventType">The event type.</param>
    /// <returns>True when appended.</returns>
    public static bool HasAppended(this HttpContext http, string eventType) =>
        http.Items.TryGetValue(RequestAuditItems.Appended, out var set) && set is ConcurrentDictionary<string, byte> types && types.ContainsKey(eventType);
}

/// <summary>Route-builder helpers for minimal APIs.</summary>
public static class AuditedRouteExtensions
{
    /// <summary>Declares an audited minimal-API route and adds the capture filter. Call it BEFORE other endpoint filters so a refusal they return is captured.</summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The route.</param>
    /// <param name="eventType">The registered event type.</param>
    /// <param name="variant">Optional fixed word for the "variant" attribute.</param>
    /// <param name="idAttribute">Optional declared attribute the route's {id} fills.</param>
    /// <param name="required">Whether the route writes its record before its effect (enforced by the middleware, PA-F03).</param>
    /// <returns>The same builder.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Add the [Audited] metadata.
    /// 2. Add the capture filter through a filter FACTORY, so the handler's parameter list is known when the route is built: the filter keeps only the
    ///    arguments bound from the route, query, body or form (PA-F07), never injected services or special parameters.
    /// </remarks>
    public static TBuilder Audited<TBuilder>(this TBuilder builder, string eventType, string? variant = null, string? idAttribute = null, bool required = false)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new AuditedAttribute(eventType) { Variant = variant, IdAttribute = idAttribute, Required = required });
        builder.AddEndpointFilterFactory((factoryContext, next) =>
        {
            var filter = new AuditCaptureEndpointFilter(AuditCaptureEndpointFilter.HarvestMask(factoryContext.MethodInfo, factoryContext.ApplicationServices));
            return invocation => filter.InvokeAsync(invocation, next);
        });
        return builder;
    }

    /// <summary>Declares a mutating minimal-API route that is deliberately not audited.</summary>
    /// <typeparam name="TBuilder">The builder type.</typeparam>
    /// <param name="builder">The route.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The same builder.</returns>
    public static TBuilder NotAudited<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new NotAuditedAttribute(reason));
}

/// <summary>The 503 answer of an action whose required audit write failed.</summary>
internal static class AuditUnavailable
{
    /// <summary>The fixed problem title (no detail about the store).</summary>
    public const string Title = "The action could not be recorded in the audit log and was not applied. Try again later.";

    /// <summary>Builds the problem body.</summary>
    /// <returns>The problem.</returns>
    public static ProblemDetails Problem()
    {
        var problem = new ProblemDetails { Status = StatusCodes.Status503ServiceUnavailable, Title = Title };
        problem.Extensions["code"] = "audit_unavailable";
        return problem;
    }
}

/// <summary>MVC capture filter for [Audited] actions (registered globally, runs outermost).</summary>
public sealed class AuditCaptureFilter : IAsyncActionFilter, IOrderedFilter
{
    /// <inheritdoc/>
    public int Order => int.MinValue;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Only actions whose endpoint carries [Audited] are touched.
    /// 2. Mark the request as reached and keep the named action arguments that are bound from the route, query, body or form (PA-F07: never
    ///    [FromServices], headers or special parameters such as the cancellation token).
    /// 3. Run the action; an AuditWriteException that escaped (a required write failed) becomes 503 and is handled; keep the result for the middleware.
    /// </remarks>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAuditedEndpointMetadata>() is null)
        {
            await next().ConfigureAwait(false);
            return;
        }

        var facts = context.HttpContext.AuditFacts();
        facts.Reached = true;
        var harvestable = context.ActionDescriptor.Parameters
            .Where(p => IsHarvestable(p.BindingInfo?.BindingSource))
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        facts.CaptureArguments(context.ActionArguments.Where(a => harvestable.Contains(a.Key)).Select(a => new KeyValuePair<string?, object?>(a.Key, a.Value)));
        var executed = await next().ConfigureAwait(false);
        if (executed.Exception is AuditWriteException && !executed.ExceptionHandled)
        {
            facts.AuditFailed = true;
            executed.Result = new ObjectResult(AuditUnavailable.Problem()) { StatusCode = StatusCodes.Status503ServiceUnavailable };
            executed.ExceptionHandled = true;
        }

        facts.ResultValue = executed.Result is ObjectResult objectResult ? objectResult.Value : null;
    }

    /// <summary>Whether a controller parameter's binding source may be harvested (PA-F07).</summary>
    /// <param name="source">The binding source (null when MVC did not infer one).</param>
    /// <returns>True for route, query, body, form and generic model binding; false for services, headers, special and custom sources.</returns>
    internal static bool IsHarvestable(BindingSource? source) =>
        source is null || source == BindingSource.Path || source == BindingSource.Query || source == BindingSource.Body || source == BindingSource.Form
        || source == BindingSource.ModelBinding;
}

/// <summary>Minimal-API capture filter for routes declared with <see cref="AuditedRouteExtensions.Audited{TBuilder}"/>.</summary>
public sealed class AuditCaptureEndpointFilter : IEndpointFilter
{
    private static readonly HashSet<Type> SpecialTypes = new()
    {
        typeof(HttpContext), typeof(HttpRequest), typeof(HttpResponse), typeof(CancellationToken), typeof(ClaimsPrincipal), typeof(Stream), typeof(PipeReader),
        typeof(IFormFile), typeof(IFormFileCollection), typeof(IFormCollection),
    };

    private readonly bool[]? _harvest;

    /// <summary>Creates the filter that harvests every argument (used only where the handler's parameters are unknown).</summary>
    public AuditCaptureEndpointFilter()
    {
    }

    /// <summary>Creates the filter with the per-position harvest mask of the handler's parameters (PA-F07).</summary>
    /// <param name="harvest">True at the positions of parameters bound from the route, query, body or form.</param>
    public AuditCaptureEndpointFilter(bool[] harvest)
    {
        _harvest = harvest;
    }

    /// <summary>Computes which handler parameters may be harvested (PA-F07).</summary>
    /// <param name="method">The route handler.</param>
    /// <param name="services">The application services (to recognise parameters the framework resolves from DI).</param>
    /// <returns>One flag per parameter position.</returns>
    /// <remarks>
    /// Steps, per parameter, mirroring the minimal-API binding rules:
    /// 1. [FromServices], [FromKeyedServices] or [FromHeader]: not harvested.
    /// 2. [FromRoute], [FromQuery], [FromBody], [FromForm] or [AsParameters]: harvested.
    /// 3. Special framework types (HttpContext, the request and response, CancellationToken, ClaimsPrincipal, streams, form files): not harvested.
    /// 4. A type registered in DI (the framework injects it): not harvested.
    /// 5. Anything else is bound from the route, query or body: harvested.
    /// </remarks>
    public static bool[] HarvestMask(MethodInfo method, IServiceProvider services)
    {
        var isService = services.GetService<IServiceProviderIsService>();
        return method.GetParameters().Select(p =>
        {
            var attributes = p.GetCustomAttributes(inherit: true);
            if (attributes.Any(a => a is IFromServiceMetadata or FromKeyedServicesAttribute or IFromHeaderMetadata))
            {
                return false;
            }

            if (attributes.Any(a => a is IFromRouteMetadata or IFromQueryMetadata or IFromBodyMetadata or IFromFormMetadata or AsParametersAttribute))
            {
                return true;
            }

            var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            if (SpecialTypes.Contains(type))
            {
                return false;
            }

            return isService?.IsService(type) != true;
        }).ToArray();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Mark the request as reached and keep the (unnamed) arguments the harvest mask allows.
    /// 2. Run the rest of the pipeline; an AuditWriteException (a required write failed) becomes 503.
    /// 3. Keep the result value (created ids, the problem code) for the middleware.
    /// </remarks>
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var facts = context.HttpContext.AuditFacts();
        facts.Reached = true;
        facts.CaptureArguments(context.Arguments
            .Where((_, i) => _harvest is null || (i < _harvest.Length && _harvest[i]))
            .Select(a => new KeyValuePair<string?, object?>(null, a)));
        try
        {
            var result = await next(context).ConfigureAwait(false);
            facts.ResultValue = result is IValueHttpResult valued ? valued.Value : result;
            return result;
        }
        catch (AuditWriteException)
        {
            facts.AuditFailed = true;
            return Results.Problem(AuditUnavailable.Problem());
        }
    }
}

/// <summary>IAuditWriter decorator that remembers, per request, which event types were appended.</summary>
public sealed class TrackingAuditWriter : IAuditWriter
{
    private readonly IAuditWriter _inner;
    private readonly IHttpContextAccessor _http;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The real writer.</param>
    /// <param name="http">The request accessor.</param>
    public TrackingAuditWriter(IAuditWriter inner, IHttpContextAccessor http)
    {
        _inner = inner;
        _http = http;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: append through the real writer; after it committed, add the event type to the current request's appended set (none outside a request).</remarks>
    public async Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        await _inner.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        if (_http.HttpContext is { } http)
        {
            if (!http.Items.TryGetValue(RequestAuditItems.Appended, out var existing) || existing is not ConcurrentDictionary<string, byte> types)
            {
                types = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
                http.Items[RequestAuditItems.Appended] = types;
            }

            types[auditEvent.EventType] = 0;
        }
    }
}

/// <summary>Writes the declared record of an audited endpoint BEFORE its effect (required, fail-closed actions).</summary>
public interface IEndpointAudit
{
    /// <summary>Writes the current endpoint's declared event as Granted, from the facts collected so far. Throws when it cannot be written.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes once the record is committed.</returns>
    /// <exception cref="AuditWriteException">The record could not be written: the action must not apply anything (the capture filter answers 503).</exception>
    Task RequireAsync(CancellationToken cancellationToken = default);
}

/// <summary>Builds the audit event of an audited endpoint from its declaration, facts, route, arguments, result and status.</summary>
public sealed class EndpointAuditEventBuilder
{
    private static readonly Regex IdentifierSafe = new("^[A-Za-z0-9._:-]+$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> PropertyCache = new();

    private readonly AuditEventTypeCatalog _catalog;
    private readonly IAuditCallerContextAccessor _context;

    /// <summary>Creates the builder.</summary>
    /// <param name="catalog">The event type catalog (definitions, secret guard).</param>
    /// <param name="context">The ambient caller context (the persona resolver, when any, comes from the request's services).</param>
    public EndpointAuditEventBuilder(AuditEventTypeCatalog catalog, IAuditCallerContextAccessor context)
    {
        _catalog = catalog;
        _context = context;
    }

    /// <summary>Gets the catalog.</summary>
    public AuditEventTypeCatalog Catalog => _catalog;

    /// <summary>Builds the event.</summary>
    /// <param name="http">The request.</param>
    /// <param name="metadata">The endpoint's declaration.</param>
    /// <param name="status">The status the outcome is derived from (200 for a pre-effect Granted record).</param>
    /// <param name="reasonOverride">A reason that wins over everything (for example UNHANDLED_EXCEPTION), or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The event.</returns>
    /// <exception cref="InvalidOperationException">The declared event type is not registered.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Look the declaration up in the catalog (category and attribute allow-list).
    /// 2. Outcome from the status; reason: the override, the action's reason, the problem code of the result, the status (none for success).
    /// 3. Typed columns from facts, route, arguments, result; the workflow version also from the route's {versionId} on workflows events.
    /// 4. Every declared attribute from facts, the variant, the {id} alias, the route (identifier-safe text, or the SHA-256 of a "...Sha256" attribute's base
    ///    value), the arguments and the result (ids, integers, flags, enum names only).
    /// 5. The ambient caller context with the persona names at the time for a user (when a resolver is registered).
    /// 6. The event's tenant only from a "tenantId" fact the action set (PA-F10: a proven webhook fire); never from the route, arguments or result.
    /// </remarks>
    public async Task<AuditEvent> BuildAsync(HttpContext http, IAuditedEndpointMetadata metadata, int status, string? reasonOverride, CancellationToken cancellationToken)
    {
        var definition = _catalog.Find(metadata.EventType) ?? throw new InvalidOperationException($"The audit event type '{metadata.EventType}' is not registered.");
        var facts = http.AuditFacts();
        var outcome = AuditReasonCodes.OutcomeOf(status);
        var reason = reasonOverride
            ?? (outcome == AuditOutcome.Granted ? null : AuditReasonCodes.Normalize(facts.ReasonCode, _catalog.Guard) ?? AuditReasonCodes.Normalize(ProblemCode(facts.ResultValue), _catalog.Guard) ?? AuditReasonCodes.OfStatus(status));

        Guid? Typed(string name, params string[] aliases)
        {
            foreach (var n in new[] { name }.Concat(aliases))
            {
                if (AsGuid(Lookup(http, facts, n, includeRoute: true).Value) is { } g)
                {
                    return g;
                }
            }

            return null;
        }

        var attributes = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var spec in definition.Attributes)
        {
            if (spec.Name == "suppressedCount")
            {
                continue;
            }

            var value = ResolveAttribute(http, facts, metadata, spec);
            if (value is not null)
            {
                attributes[spec.Name] = value;
            }
        }

        var caller = _context.Current;
        if (caller.PrincipalType == AuditPrincipalType.User && caller.PersonaAtTime is null && caller.UserId is { } userId && caller.TenantId is { } tenantId
            && http.RequestServices.GetService<IAuditPersonaResolver>() is { } resolver)
        {
            try
            {
                caller = caller with { PersonaAtTime = await resolver.ResolveAsync(tenantId, userId, cancellationToken).ConfigureAwait(false) };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The persona is a convenience column; the record is still written without it.
            }
        }

        return new AuditEvent
        {
            Category = definition.Category,
            EventType = definition.EventType,
            Outcome = outcome,
            ReasonCode = reason,
            ProjectId = Typed("projectId"),
            WorkflowId = Typed("workflowId"),
            WorkflowVersionId = definition.Category == "workflows" ? Typed("workflowVersionId", "versionId") : Typed("workflowVersionId"),
            RunId = Typed("runId"),
            TenantId = facts.Values.TryGetValue("tenantId", out var tenantFact) ? AsGuid(tenantFact) : null,
            Attributes = attributes,
            Caller = caller,
        };
    }

    /// <summary>Resolves one declared attribute.</summary>
    /// <param name="http">The request.</param>
    /// <param name="facts">The facts.</param>
    /// <param name="metadata">The declaration.</param>
    /// <param name="spec">The attribute's declaration.</param>
    /// <returns>A value of the declared kind, or null.</returns>
    /// <remarks>
    /// Steps: an action fact wins (converted to the kind); "variant" takes the declaration's variant; the declared {id} alias reads the route's id; a
    /// "...Sha256" digest hashes the route value of its base name; otherwise facts, route, arguments and result are searched by name and converted (route
    /// text only when identifier-safe and short enough, otherwise "invalid"; body text is never taken).
    /// </remarks>
    private object? ResolveAttribute(HttpContext http, EndpointAuditFacts facts, IAuditedEndpointMetadata metadata, AuditAttributeSpec spec)
    {
        if (facts.Withheld.Contains(spec.Name))
        {
            return null;
        }

        if (spec.Name == "variant" && metadata.Variant is not null && !facts.Values.ContainsKey("variant"))
        {
            return metadata.Variant;
        }

        if (spec.Kind == AuditAttributeKind.HashHex && spec.Name.EndsWith("Sha256", StringComparison.Ordinal) && !facts.Values.ContainsKey(spec.Name))
        {
            var baseName = spec.Name[..^"Sha256".Length];
            return http.Request.RouteValues.TryGetValue(baseName, out var raw) && raw?.ToString() is { Length: > 0 } text
                ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant()
                : null;
        }

        var (found, fromRoute, fromFacts) = metadata.IdAttribute == spec.Name && !facts.Values.ContainsKey(spec.Name) && http.Request.RouteValues.TryGetValue("id", out var id)
            ? (id, true, false)
            : Lookup(http, facts, spec.Name, includeRoute: true);
        if (found is null)
        {
            return null;
        }

        switch (spec.Kind)
        {
            case AuditAttributeKind.Guid:
                return AsGuid(found);
            case AuditAttributeKind.Int:
                return found switch { int i => i, long l when l is >= int.MinValue and <= int.MaxValue => (int)l, short s => (int)s, _ => null };
            case AuditAttributeKind.Bool:
                return found is bool b ? b : null;
            case AuditAttributeKind.HashHex:
                return fromFacts && found is string hex ? hex : null;
            default:
                if (found is Enum e)
                {
                    var name = e.ToString();
                    return name.Length <= spec.MaxLength ? name : null;
                }

                if (found is string text && (fromFacts || fromRoute))
                {
                    // PA-F08: fact text gets the same identifier-safe check and secret guard as route text (a fact can echo a caller's query value).
                    return text.Length <= spec.MaxLength && IdentifierSafe.IsMatch(text) && _catalog.Guard.FindMatch(text) is null ? text : "invalid";
                }

                return null;
        }
    }

    /// <summary>Searches facts, route values, named and object arguments, and the result value for a name.</summary>
    /// <param name="http">The request.</param>
    /// <param name="facts">The facts.</param>
    /// <param name="name">The name (case-insensitive).</param>
    /// <param name="includeRoute">Whether route values are searched.</param>
    /// <returns>The raw value and where it came from.</returns>
    /// <remarks>Steps: a withheld name has no value (PA-F07); then facts, route values, harvested arguments (named scalars, then scalar properties), and
    /// the result value, in that order.</remarks>
    private static (object? Value, bool FromRoute, bool FromFacts) Lookup(HttpContext http, EndpointAuditFacts facts, string name, bool includeRoute)
    {
        if (facts.Withheld.Contains(name))
        {
            return (null, false, false);
        }

        if (facts.Values.TryGetValue(name, out var fact) && fact is not null)
        {
            return (fact, false, true);
        }

        if (includeRoute)
        {
            foreach (var (key, value) in http.Request.RouteValues)
            {
                if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase) && value is not null)
                {
                    return (value, true, false);
                }
            }
        }

        foreach (var (argName, argValue) in facts.Arguments)
        {
            if (argValue is null)
            {
                continue;
            }

            if (argName is not null && string.Equals(argName, name, StringComparison.OrdinalIgnoreCase) && IsScalar(argValue))
            {
                return (argValue, false, false);
            }

            if (PropertyOf(argValue, name) is { } property)
            {
                return (property, false, false);
            }
        }

        return facts.ResultValue is { } result && PropertyOf(result, name) is { } resultProperty ? (resultProperty, false, false) : (null, false, false);
    }

    /// <summary>Reads a scalar property (id, integer, flag, enum) of a platform-defined or anonymous object; never text, never framework objects.</summary>
    /// <param name="instance">The object.</param>
    /// <param name="name">The property name (case-insensitive).</param>
    /// <returns>The value, or null.</returns>
    private static object? PropertyOf(object instance, string name)
    {
        var type = instance.GetType();
        var isPlatform = type.Namespace?.StartsWith("AgentPlatform", StringComparison.Ordinal) == true;
        var isAnonymous = type.Name.Contains("AnonymousType", StringComparison.Ordinal);
        if (!isPlatform && !isAnonymous)
        {
            return null;
        }

        var properties = PropertyCache.GetOrAdd(type, t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && IsScalarType(Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase));
        if (!properties.TryGetValue(name, out var property))
        {
            return null;
        }

        try
        {
            return property.GetValue(instance);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Whether a value is an id, integer, flag or enum (the only kinds taken from arguments and results).</summary>
    private static bool IsScalar(object value) => IsScalarType(value.GetType());

    /// <summary>Whether a type is Guid, int, long, bool or an enum.</summary>
    private static bool IsScalarType(Type type) => type == typeof(Guid) || type == typeof(int) || type == typeof(long) || type == typeof(bool) || type.IsEnum;

    /// <summary>A non-empty GUID from a GUID or its text, else null.</summary>
    private static Guid? AsGuid(object? value) => value switch
    {
        Guid g when g != Guid.Empty => g,
        string s when Guid.TryParse(s, out var parsed) && parsed != Guid.Empty => parsed,
        _ => null,
    };

    /// <summary>Reads the machine-readable code of a problem answer (ProblemDetails "code" extension, or a "code" property of a platform or anonymous body).</summary>
    /// <param name="value">The result value.</param>
    /// <returns>The code, or null.</returns>
    private static string? ProblemCode(object? value)
    {
        if (value is ProblemDetails problem)
        {
            return problem.Extensions.TryGetValue("code", out var code) ? code?.ToString() : null;
        }

        if (value is null)
        {
            return null;
        }

        var type = value.GetType();
        if (type.Namespace?.StartsWith("AgentPlatform", StringComparison.Ordinal) != true && !type.Name.Contains("AnonymousType", StringComparison.Ordinal))
        {
            return null;
        }

        var property = type.GetProperty("code", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        return property?.PropertyType == typeof(string) ? property.GetValue(value) as string : null;
    }
}

/// <summary>The IEndpointAudit implementation.</summary>
public sealed class EndpointAudit : IEndpointAudit
{
    private readonly IHttpContextAccessor _http;
    private readonly EndpointAuditEventBuilder _builder;
    private readonly IAuditWriter _writer;

    /// <summary>Creates the service.</summary>
    /// <param name="http">The request accessor.</param>
    /// <param name="builder">Builds the record.</param>
    /// <param name="writer">The (tracking) writer.</param>
    public EndpointAudit(IHttpContextAccessor http, EndpointAuditEventBuilder builder, IAuditWriter writer)
    {
        _http = http;
        _builder = builder;
        _writer = writer;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. The current request must be an [Audited] endpoint (otherwise a programming error).
    /// 2. Build the declared event as Granted from the facts collected so far and append it; a failure propagates (the capture filter answers 503).
    /// 3. Mark the facts as pre-written so the middleware writes a second, Denied or Error, record only when the action is then refused.
    /// </remarks>
    public async Task RequireAsync(CancellationToken cancellationToken = default)
    {
        var http = _http.HttpContext ?? throw new InvalidOperationException("RequireAsync is only valid during an HTTP request.");
        var metadata = http.GetEndpoint()?.Metadata.GetMetadata<IAuditedEndpointMetadata>()
            ?? throw new InvalidOperationException("RequireAsync is only valid on an [Audited] endpoint.");
        var auditEvent = await _builder.BuildAsync(http, metadata, StatusCodes.Status200OK, null, cancellationToken).ConfigureAwait(false);
        await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        http.AuditFacts().PreWritten = true;
    }
}

/// <summary>The request audit's own event types (category "access" and "platform").</summary>
public sealed class RequestAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of the access events.</summary>
    public const string AccessCategory = "access";

    /// <summary>The category of the platform pipeline events.</summary>
    public const string PlatformCategory = "platform";

    /// <summary>A request was refused with 401 (coalesced).</summary>
    public const string AuthenticationFailed = "access.authentication.failed";

    /// <summary>A request was refused with 403 (coalesced).</summary>
    public const string AuthorizationDenied = "access.authorization.denied";

    /// <summary>The first authenticated user request of a token id (once per token, deferred).</summary>
    public const string SessionFirstSeen = "access.session.first-seen";

    /// <summary>An [Audited] endpoint completed without its audit pipeline (a misconfiguration made visible).</summary>
    public const string RequestUnaudited = "platform.request.unaudited";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            AuthenticationFailed,
            AccessCategory,
            AuditAttributeSpec.Text("method", 10, loggable: true),
            AuditAttributeSpec.Text("route", 200, loggable: true),
            AuditAttributeSpec.Integer("suppressedCount", loggable: true)),
        AuditEventTypeDefinition.Of(
            AuthorizationDenied,
            AccessCategory,
            AuditAttributeSpec.Text("method", 10, loggable: true),
            AuditAttributeSpec.Text("route", 200, loggable: true),
            AuditAttributeSpec.Text("permission", 100, loggable: true),
            AuditAttributeSpec.Text("requiredKind", 10, loggable: true),
            AuditAttributeSpec.Integer("suppressedCount", loggable: true)),
        AuditEventTypeDefinition.Of(
            SessionFirstSeen,
            AccessCategory,
            AuditAttributeSpec.Integer("suppressedCount", loggable: true)),
        AuditEventTypeDefinition.Of(
            RequestUnaudited,
            PlatformCategory,
            AuditAttributeSpec.Text("method", 10, loggable: true),
            AuditAttributeSpec.Text("route", 200, loggable: true),
            AuditAttributeSpec.Integer("status", loggable: true),
            AuditAttributeSpec.Text("declaredType", 100, loggable: true)),
    };
}

//// <summary>The request audit middleware: declared records, 401/403 rows, the unaudited fallback and the session row. Place it before authentication.</summary>
public sealed class RequestAuditMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestAuditMiddleware> _logger;

    /// <summary>Creates the middleware.</summary>
    /// <param name="next">The next delegate.</param>
    /// <param name="logger">Logs failed best-effort writes and the unaudited fallback (event types and exception types only).</param>
    public RequestAuditMiddleware(RequestDelegate next, ILogger<RequestAuditMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Runs the request, then writes what it owes to the audit trail.</summary>
    /// <param name="http">The request.</param>
    /// <param name="builder">Builds declared records.</param>
    /// <param name="writer">The (tracking) writer.</param>
    /// <param name="queue">The deferred coalescing queue.</param>
    /// <param name="context">The ambient caller context.</param>
    /// <param name="sessions">The token ids that already wrote their first-seen row.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Run the rest of the pipeline. A BadHttpRequestException escaping an [Audited] endpoint writes its record with the exception's status (Denied,
    ///    VALIDATION_FAILED for 400; PA-F06); any other exception writes it as Error (UNHANDLED_EXCEPTION). Both are rethrown.
    /// 2. A reached [Audited] endpoint writes its declared record (see WriteDeclaredAsync).
    /// 3. Otherwise every 401 and 403 is queued as a coalesced access row.
    /// 4. Otherwise an unreached [Audited] endpoint that answered 4xx (a binding failure before the endpoint ran) writes its declared record as Denied (PA-F06).
    /// 5. Otherwise an [Audited] endpoint that completed unreached with 2xx or 5xx writes platform.request.unaudited and logs an Error (429 writes nothing).
    /// 6. A user's first request with a new token id queues access.session.first-seen.
    /// Every record of an ANONYMOUS caller is queued, never written on this thread (PA-F01; see WriteOrQueueAsync).
    /// </remarks>
    public async Task InvokeAsync(HttpContext http, EndpointAuditEventBuilder builder, IAuditWriter writer, IAuditDeferredQueue queue, IAuditCallerContextAccessor context, AuditSessionCache sessions)
    {
        var declared = http.GetEndpoint()?.Metadata.GetMetadata<IAuditedEndpointMetadata>();
        try
        {
            await _next(http).ConfigureAwait(false);
        }
        catch (BadHttpRequestException bad) when (declared is not null)
        {
            await WriteOrQueueAsync(http, declared.EventType, () => builder.BuildAsync(http, declared, bad.StatusCode, null, CancellationToken.None), writer, queue).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (declared is not null && ex is not OperationCanceledException)
        {
            await WriteOrQueueAsync(http, declared.EventType, () => builder.BuildAsync(http, declared, StatusCodes.Status500InternalServerError, AuditReasonCodes.UnhandledException, CancellationToken.None), writer, queue).ConfigureAwait(false);
            throw;
        }

        var status = http.Response.StatusCode;
        var facts = http.PeekAuditFacts();
        if (declared is not null && facts?.Reached == true)
        {
            await WriteDeclaredAsync(http, declared, facts, status, builder, writer, queue).ConfigureAwait(false);
        }
        else if (status is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)
        {
            EnqueueAccessFailure(http, status, queue, context);
        }
        else if (declared is not null && status is >= 400 and < 500 && status != StatusCodes.Status429TooManyRequests)
        {
            await WriteOrQueueAsync(http, declared.EventType, () => builder.BuildAsync(http, declared, status, null, CancellationToken.None), writer, queue).ConfigureAwait(false);
        }
        else if (declared is not null && status != StatusCodes.Status429TooManyRequests)
        {
            await WriteUnauditedAsync(http, declared, status, writer, queue, context).ConfigureAwait(false);
        }

        NoteSession(http, status, queue, context, sessions);
    }

    /// <summary>Writes the declared record of a reached endpoint.</summary>
    /// <param name="http">The request.</param>
    /// <param name="declared">The declaration.</param>
    /// <param name="facts">The facts.</param>
    /// <param name="status">The final status.</param>
    /// <param name="builder">Builds the record.</param>
    /// <param name="writer">The writer.</param>
    /// <param name="queue">The deferred queue (anonymous callers and the AUDIT_WRITE_FAILED row).</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The action wrote everything itself (Handled): nothing more.
    /// 2. A required write failed (503 already answered): queue a deferred Error row AUDIT_WRITE_FAILED of the declared type, best effort (PA-F12).
    /// 3. A pre-written Granted record: nothing more on success; on a refusal or failure write the same type again as Denied or Error (WA-F12).
    /// 4. A component adapter already appended the declared type in this request: nothing more.
    /// 5. A Required endpoint that succeeded WITHOUT its pre-effect write: log an Error and write the record with reason REQUIRED_NOT_PREWRITTEN (PA-F03).
    /// 6. Otherwise write the record, best effort (a failure is logged and counted; the answer is unchanged); an anonymous caller's record is queued.
    /// </remarks>
    private async Task WriteDeclaredAsync(HttpContext http, IAuditedEndpointMetadata declared, EndpointAuditFacts facts, int status, EndpointAuditEventBuilder builder, IAuditWriter writer, IAuditDeferredQueue queue)
    {
        if (facts.Handled)
        {
            return;
        }

        if (facts.AuditFailed)
        {
            await QueueAuditWriteFailedAsync(http, declared, builder, queue).ConfigureAwait(false);
            return;
        }

        string? reasonOverride = null;
        if (facts.PreWritten)
        {
            if (status < 400)
            {
                return;
            }
        }
        else if (http.HasAppended(declared.EventType))
        {
            return;
        }
        else if (declared.Required && status < 400)
        {
            _logger.LogError("The required audited endpoint {Route} ({EventType}) completed with {Status} without writing its record before the effect; it was written afterwards with reason {Reason}.", RouteOf(http), declared.EventType, status, AuditReasonCodes.RequiredNotPrewritten);
            reasonOverride = AuditReasonCodes.RequiredNotPrewritten;
        }

        await WriteOrQueueAsync(http, declared.EventType, () => builder.BuildAsync(http, declared, status, reasonOverride, CancellationToken.None), writer, queue).ConfigureAwait(false);
    }

    /// <summary>Queues the deferred Error row of a required write that failed (PA-F12); never throws.</summary>
    /// <param name="http">The request.</param>
    /// <param name="declared">The declaration.</param>
    /// <param name="builder">Builds the record.</param>
    /// <param name="queue">The deferred queue.</param>
    /// <returns>A task.</returns>
    /// <remarks>Steps: build the declared event with status 503 and reason AUDIT_WRITE_FAILED; queue it keyed by event type and principal (a burst of
    /// failures while the store is down coalesces into one row plus a count); a failure to build or queue is logged by exception type.</remarks>
    private async Task QueueAuditWriteFailedAsync(HttpContext http, IAuditedEndpointMetadata declared, EndpointAuditEventBuilder builder, IAuditDeferredQueue queue)
    {
        try
        {
            var auditEvent = await builder.BuildAsync(http, declared, StatusCodes.Status503ServiceUnavailable, AuditReasonCodes.AuditWriteFailed, CancellationToken.None).ConfigureAwait(false);
            var caller = auditEvent.Caller;
            var principal = caller?.UserId?.ToString() ?? caller?.ClientId ?? "-";
            queue.Enqueue(auditEvent, $"audit-write-failed|{declared.EventType}|{principal}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The failed required audit write of {EventType} could not be queued for the audit log ({FailureType}).", declared.EventType, ex.GetType().Name);
        }
    }

    /// <summary>Builds a record and writes it inline, or queues it when the caller is anonymous (PA-F01); never throws.</summary>
    /// <param name="http">The request.</param>
    /// <param name="eventType">The event type (for the log line).</param>
    /// <param name="build">Builds the event (its caller context captured now).</param>
    /// <param name="writer">The writer.</param>
    /// <param name="queue">The deferred queue.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the event; a failure is logged by exception type.
    /// 2. A caller with a validated identity: append on this thread, best effort.
    /// 3. An Anonymous caller: never take the chain lock here. Queue the event, keyed by source group, event type, outcome, reason and route template, so
    ///    a flood coalesces into one row plus a suppressed count under the anonymous global cap. A Granted record whose tenant the action PROVED (a webhook
    ///    with the right secret, PA-F10) is keyed per request instead, so separate fires are not folded together; it goes to the authenticated lane.
    /// </remarks>
    private async Task WriteOrQueueAsync(HttpContext http, string eventType, Func<Task<AuditEvent>> build, IAuditWriter writer, IAuditDeferredQueue queue)
    {
        AuditEvent auditEvent;
        try
        {
            auditEvent = await build().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be built ({FailureType}); the answer stands.", eventType, ex.GetType().Name);
            return;
        }

        if ((auditEvent.Caller?.PrincipalType ?? AuditPrincipalType.Anonymous) != AuditPrincipalType.Anonymous)
        {
            await WriteBestEffortAsync(writer, () => Task.FromResult(auditEvent), eventType).ConfigureAwait(false);
            return;
        }

        try
        {
            var key = $"anonymous|{AuditSourceGroup.Of(auditEvent.Caller?.CallerIp)}|{auditEvent.EventType}|{auditEvent.Outcome}|{auditEvent.ReasonCode}|{RouteOf(http)}";
            if (auditEvent.TenantId is not null && auditEvent.Outcome == AuditOutcome.Granted)
            {
                key += "|" + http.TraceIdentifier;
            }

            queue.Enqueue(auditEvent, key);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} of an anonymous caller could not be queued ({FailureType}).", eventType, ex.GetType().Name);
        }
    }

    /// <summary>Queues a coalesced 401 or 403 row; never throws, never takes the chain lock on this thread.</summary>
    /// <param name="http">The request.</param>
    /// <param name="status">401 or 403.</param>
    /// <param name="queue">The deferred queue.</param>
    /// <param name="context">The caller context (captured now).</param>
    /// <remarks>
    /// Steps:
    /// 1. Reason: the stashed one (authentication event or authorization handler); else for 401 TenantUnresolved (authenticated), TokenInvalid (a bearer was
    ///    sent) or TokenMissing; for 403 Forbidden.
    /// 2. Route: the endpoint's route template, else the fixed marker [unmatched] (PA-F02: never path text).
    /// 3. Key: source group, status, reason, route and principal id; enqueue with the captured caller (the queue picks the lane from the caller).
    /// </remarks>
    private void EnqueueAccessFailure(HttpContext http, int status, IAuditDeferredQueue queue, IAuditCallerContextAccessor context)
    {
        try
        {
            var reason = http.Items.TryGetValue(RequestAuditItems.AccessReason, out var stashed) && stashed is string s
                ? s
                : status == StatusCodes.Status403Forbidden
                    ? "Forbidden"
                    : http.User.Identity?.IsAuthenticated == true
                        ? "TenantUnresolved"
                        : http.Request.Headers.Authorization.Count > 0 ? "TokenInvalid" : "TokenMissing";
            var caller = context.Current;
            var route = RouteOf(http);
            var attributes = new Dictionary<string, object?> { ["method"] = Clip(http.Request.Method, 10), ["route"] = route };
            if (status == StatusCodes.Status403Forbidden)
            {
                attributes["permission"] = http.Items.TryGetValue(RequestAuditItems.AccessPermission, out var p) ? p as string : null;
                attributes["requiredKind"] = http.Items.TryGetValue(RequestAuditItems.AccessRequiredKind, out var k) ? k as string : null;
            }

            var auditEvent = new AuditEvent
            {
                Category = RequestAuditEventTypes.AccessCategory,
                EventType = status == StatusCodes.Status401Unauthorized ? RequestAuditEventTypes.AuthenticationFailed : RequestAuditEventTypes.AuthorizationDenied,
                Outcome = AuditOutcome.Denied,
                ReasonCode = reason,
                Caller = caller,
                Attributes = attributes,
            };
            var principal = caller.UserId?.ToString() ?? caller.ClientId ?? "-";
            queue.Enqueue(auditEvent, $"{AuditSourceGroup.Of(caller.CallerIp)}|{status}|{reason}|{route}|{principal}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("A {Status} answer could not be queued for the audit log ({FailureType}).", status, ex.GetType().Name);
        }
    }

    /// <summary>Writes the unaudited fallback row (queued for an anonymous caller) and logs an Error.</summary>
    /// <param name="http">The request.</param>
    /// <param name="declared">The declaration the endpoint did not honour.</param>
    /// <param name="status">The final status.</param>
    /// <param name="writer">The writer.</param>
    /// <param name="queue">The deferred queue.</param>
    /// <param name="context">The caller context (captured now).</param>
    /// <returns>A task.</returns>
    private async Task WriteUnauditedAsync(HttpContext http, IAuditedEndpointMetadata declared, int status, IAuditWriter writer, IAuditDeferredQueue queue, IAuditCallerContextAccessor context)
    {
        _logger.LogError("The audited endpoint {Route} ({EventType}) completed with {Status} without writing its audit record; a fallback record was written.", RouteOf(http), declared.EventType, status);
        await WriteOrQueueAsync(
            http,
            RequestAuditEventTypes.RequestUnaudited,
            () => Task.FromResult(new AuditEvent
            {
                Category = RequestAuditEventTypes.PlatformCategory,
                EventType = RequestAuditEventTypes.RequestUnaudited,
                Outcome = AuditReasonCodes.OutcomeOf(status),
                ReasonCode = AuditReasonCodes.OfStatus(status),
                Caller = context.Current,
                Attributes = new Dictionary<string, object?>
                {
                    ["method"] = Clip(http.Request.Method, 10),
                    ["route"] = RouteOf(http),
                    ["status"] = status,
                    ["declaredType"] = Clip(declared.EventType, 100),
                },
            }),
            writer,
            queue).ConfigureAwait(false);
    }

    /// <summary>Queues the session row for a user's first request with a new token id (bounded memory; best effort; the authenticated lane).</summary>
    /// <param name="http">The request.</param>
    /// <param name="status">The final status.</param>
    /// <param name="queue">The deferred queue.</param>
    /// <param name="context">The caller context.</param>
    /// <param name="sessions">The token ids already seen.</param>
    /// <remarks>Steps: only an authenticated USER request that was not answered 401 and carries a jti; the first sighting of the jti (bounded cache) queues
    /// one access.session.first-seen row keyed by the jti; a queueing failure is logged by exception type.</remarks>
    private void NoteSession(HttpContext http, int status, IAuditDeferredQueue queue, IAuditCallerContextAccessor context, AuditSessionCache sessions)
    {
        if (status == StatusCodes.Status401Unauthorized || http.User.Identity?.IsAuthenticated != true
            || http.User.FindFirst(AuditClaimNames.PrincipalKind)?.Value != "user" || http.User.FindFirst("jti")?.Value is not { Length: > 0 } jti)
        {
            return;
        }

        if (!sessions.TryMarkFirst(jti))
        {
            return;
        }

        try
        {
            queue.Enqueue(
                new AuditEvent { Category = RequestAuditEventTypes.AccessCategory, EventType = RequestAuditEventTypes.SessionFirstSeen, Outcome = AuditOutcome.Granted, Caller = context.Current },
                "session|" + jti);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The session record could not be queued ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>Builds and appends an event; a failure is logged (event type and exception type) and never thrown.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="build">Builds the event.</param>
    /// <param name="eventType">The event type (for the log line).</param>
    /// <returns>A task.</returns>
    private async Task WriteBestEffortAsync(IAuditWriter writer, Func<Task<AuditEvent>> build, string eventType)
    {
        try
        {
            await writer.AppendAsync(await build().ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The platform audit event {EventType} could not be written ({FailureType}); the answer stands.", eventType, ex.GetType().Name);
        }
    }

    /// <summary>The endpoint's route template, else the fixed marker [unmatched] (PA-F02: path text is attacker-chosen and may hold personal data).</summary>
    /// <param name="http">The request.</param>
    /// <returns>The route text.</returns>
    internal static string RouteOf(HttpContext http) =>
        http.GetEndpoint() is RouteEndpoint route && route.RoutePattern.RawText is { } template ? Clip(template, 200) : AuditReasonCodes.UnmatchedRoute;

    /// <summary>Cuts a text to a maximum length.</summary>
    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}

// <summary>Registers and adds the request audit.</summary>
public static class RequestAuditExtensions
{
    /// <summary>Registers the audited-endpoint pipeline (call after AddPlatformAuditing, AddAuditAspNetCore and the deferred queue registration).</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Decorate the writer so each request knows which event types it appended.
    /// 2. Register the request event types, the event builder, the required-write service and the first-seen token cache.
    /// 3. Add the MVC capture filter globally (it only acts on [Audited] actions).
    /// </remarks>
    public static IServiceCollection AddRequestAudit(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.Replace(ServiceDescriptor.Singleton<IAuditWriter>(sp =>
            new TrackingAuditWriter(ActivatorUtilities.CreateInstance<AuditWriter>(sp), sp.GetRequiredService<IHttpContextAccessor>())));
        services.AddSingleton<IAuditEventTypeProvider, RequestAuditEventTypes>();
        services.TryAddSingleton<EndpointAuditEventBuilder>();
        services.TryAddSingleton<IEndpointAudit, EndpointAudit>();
        services.TryAddSingleton(_ => new AuditSessionCache());
        services.Configure<MvcOptions>(options => options.Filters.Add(new AuditCaptureFilter()));
        return services;
    }

    /// <summary>Adds the request audit middleware. Place it after CORS and BEFORE authentication, so it also sees 401 and 403 answers.</summary>
    /// <param name="app">The pipeline.</param>
    /// <returns>The same pipeline.</returns>
    public static IApplicationBuilder UseRequestAudit(this IApplicationBuilder app) => app.UseMiddleware<RequestAuditMiddleware>();
}
