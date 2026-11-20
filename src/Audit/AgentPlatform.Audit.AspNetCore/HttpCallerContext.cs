// File: HttpCallerContext.cs
// Builds the audit caller context from the current HTTP request (build-connector-credentials part 1b; owner: "capture the caller, called IP, machine name,
// caller identity and other additional fields").
//
// Network side (never trusted from headers unless the connection came from a configured proxy):
//   CallerIp        HttpContext.Connection.RemoteIpAddress, the real peer of the TCP connection (IPv4-mapped IPv6 unmapped).
//   ForwardedFor    the right-most untrusted hop of X-Forwarded-For, ONLY when the immediate peer is in Audit:TrustedProxies; otherwise null (a spoofed
//                   header from an untrusted peer is ignored completely).
//   UserAgent       the header, stripped of control characters and truncated by the writer. Sanitized, not guarded: an attacker picks it.
// Identity side (only from claims the authentication already VALIDATED; an unauthenticated request is Anonymous with none of these):
//   PrincipalType   the platform scheme stamps ap_principal_kind (user or service) on the Platform API; the Credential Broker has only service tokens, marked
//                   by token_use=service. Authenticated without either marker: User.
//   ClientId, TokenId (jti), TokenIssuer (iss), TokenAudience (aud), TenantId (tenant_id), UserId (sub, users only), PersonaAtTime (persona, when a host
//   supplies the claim). The key id (kid) is never read.
//   CallerHostReported  the signed "host" claim a Runner token carries (the machine name the signer ASSERTED). It is recorded under that name because
//                       nothing verified it: it is not reverse-resolved and never used for a decision.
// Called side: machine name, process id, service name and version of this process, the listening address and the matched route template (the fixed
// marker "[unmatched]" when no endpoint matched, never the raw path; never the query string), the trace id of the
// current activity and the ASP.NET request id as the correlation id.

using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentPlatform.Audit.AspNetCore;

/// <summary>Claim names the context builder reads.</summary>
public static class AuditClaimNames
{
    /// <summary>The signed host claim a Runner token carries (the signer's asserted machine name; optional, never trusted).</summary>
    public const string Host = "host";

    /// <summary>The persona claim, when a host supplies one.</summary>
    public const string Persona = "persona";

    /// <summary>The principal kind the Platform API's scheme stamps.</summary>
    public const string PrincipalKind = "ap_principal_kind";
}

/// <summary>HttpContext.Items keys a host fills so the audit context can carry facts only the host resolved.</summary>
public static class AuditHttpItems
{
    /// <summary>The service account id (a <see cref="Guid"/>) a host resolved after authorization; the context builder copies it to ServiceAccountId.</summary>
    public const string ServiceAccountId = "audit.service_account_id";
}

/// <summary>Builds <see cref="AuditCallerContext"/> from an <see cref="HttpContext"/>.</summary>
public sealed class HttpAuditCallerContextFactory
{
    private readonly AuditCallerContextBuilder _builder;
    private readonly TrustedProxyList _trusted;

    /// <summary>Creates the factory.</summary>
    /// <param name="builder">Stamps the called side.</param>
    /// <param name="trusted">The configured trusted proxies.</param>
    public HttpAuditCallerContextFactory(AuditCallerContextBuilder builder, TrustedProxyList trusted)
    {
        _builder = builder;
        _trusted = trusted;
    }

    /// <summary>Builds the context of a request.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The context.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Network side: the real remote address; X-Forwarded-For only through the trusted-proxy rule; the user agent.
    /// 2. Identity side: only when the request is authenticated, read the validated claims; otherwise Anonymous.
    /// 3. Called side: the listening address and path (no query), the trace id, the request id; then stamp machine, process, service and version.
    /// </remarks>
    public AuditCallerContext Build(HttpContext http)
    {
        var peer = http.Connection.RemoteIpAddress;
        var forwarded = _trusted.Any ? _trusted.ResolveForwardedFor(peer, http.Request.Headers["X-Forwarded-For"].ToString()) : null;
        var user = http.User;
        var authenticated = user.Identity?.IsAuthenticated == true;

        var context = new AuditCallerContext
        {
            CorrelationId = http.TraceIdentifier,
            TraceId = Activity.Current?.TraceId.ToString(),
            CallerIp = peer is null ? null : (peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer).ToString(),
            ForwardedFor = forwarded,
            UserAgent = AuditFieldLimits.Clean(http.Request.Headers.UserAgent.ToString(), AuditFieldLimits.UserAgent),
            CalledEndpoint = CalledEndpoint(http),
        };

        if (authenticated)
        {
            context = WithIdentity(context, user);
            if (http.Items.TryGetValue(AuditHttpItems.ServiceAccountId, out var account) && account is Guid accountId && context.PrincipalType == AuditPrincipalType.Service)
            {
                context = context with { ServiceAccountId = accountId };
            }
        }

        return _builder.WithCalledSide(context);
    }

    /// <summary>Adds the validated identity claims to a context.</summary>
    /// <param name="context">The context with its network side set.</param>
    /// <param name="user">The authenticated principal.</param>
    /// <returns>The context with identity fields.</returns>
    private static AuditCallerContext WithIdentity(AuditCallerContext context, ClaimsPrincipal user)
    {
        var kind = First(user, AuditClaimNames.PrincipalKind);
        var isService = string.Equals(kind, "service", StringComparison.Ordinal) || (kind is null && string.Equals(First(user, "token_use"), "service", StringComparison.Ordinal));
        var subject = First(user, "sub", ClaimTypes.NameIdentifier);
        Guid? tenant = Guid.TryParse(First(user, "tenant_id"), out var t) && t != Guid.Empty ? t : null;
        return context with
        {
            PrincipalType = isService ? AuditPrincipalType.Service : AuditPrincipalType.User,
            TenantId = tenant,
            ClientId = isService ? First(user, "client_id") ?? subject : null,
            UserId = !isService && Guid.TryParse(subject, out var u) && u != Guid.Empty ? u : null,
            PersonaAtTime = isService ? null : First(user, AuditClaimNames.Persona),
            TokenId = First(user, "jti"),
            TokenIssuer = First(user, "iss"),
            TokenAudience = First(user, "aud"),
            CallerHostReported = isService ? First(user, AuditClaimNames.Host) : null,
        };
    }

    /// <summary>Reads the first non-empty value of the given claim types, in order.</summary>
    /// <param name="user">The authenticated principal.</param>
    /// <param name="types">Claim types to try, most specific first.</param>
    /// <returns>The value, or null when none of the types has a non-empty value.</returns>
    /// <remarks>Steps: for each claim type in order, read its first claim; return the first value that is not blank; otherwise null.</remarks>
    private static string? First(ClaimsPrincipal user, params string[] types)
    {
        foreach (var type in types)
        {
            var value = user.FindFirst(type)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>The called endpoint: the listening address and the matched ROUTE TEMPLATE (build-platform-audit, T3/T9: a path segment can carry a name, such
    /// as an asset name, so the template is recorded instead); the fixed marker "/[unmatched]" when no endpoint matched (PA-F02: the raw path is attacker
    /// text and may hold personal data). Never the query string.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The endpoint text.</returns>
    private static string CalledEndpoint(HttpContext http)
    {
        var local = http.Connection.LocalIpAddress;
        var address = local is null ? "-" : (local.IsIPv4MappedToIPv6 ? local.MapToIPv4() : local).ToString();
        var path = http.GetEndpoint() is Microsoft.AspNetCore.Routing.RouteEndpoint { RoutePattern.RawText: { } template }
            ? (template.StartsWith('/') ? template : "/" + template)
            : "/" + AuditReasonCodes.UnmatchedRoute;
        return $"{http.Request.Scheme}://{address}:{http.Connection.LocalPort}{http.Request.PathBase}{path}";
    }
}

/// <summary>Registers the ASP.NET part of the audit component.</summary>
public static class AuditAspNetCoreExtensions
{
    /// <summary>Makes the ambient audit caller context follow the current request.</summary>
    /// <param name="services">The service collection (AddPlatformAuditing must be called too).</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register IHttpContextAccessor and the trusted proxy list built from Audit:TrustedProxies.
    /// 2. Replace the ambient accessor with one whose HTTP source builds the context of the current request. It is lazy: the principal part is read when an
    ///    event is written, so an event written after authentication carries the validated identity and one written during a failed authentication does not.
    /// </remarks>
    public static IServiceCollection AddAuditAspNetCore(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.TryAddSingleton(sp => new TrustedProxyList(sp.GetRequiredService<AuditOptions>().TrustedProxies));
        services.TryAddSingleton(sp => new HttpAuditCallerContextFactory(sp.GetRequiredService<AuditCallerContextBuilder>(), sp.GetRequiredService<TrustedProxyList>()));
        services.Replace(ServiceDescriptor.Singleton<IAuditCallerContextAccessor>(sp =>
        {
            var http = sp.GetRequiredService<IHttpContextAccessor>();
            var factory = sp.GetRequiredService<HttpAuditCallerContextFactory>();
            return new AuditCallerContextAccessor(sp.GetRequiredService<AuditCallerContextBuilder>(), () => http.HttpContext is { } context ? factory.Build(context) : null);
        }));
        return services;
    }
}
