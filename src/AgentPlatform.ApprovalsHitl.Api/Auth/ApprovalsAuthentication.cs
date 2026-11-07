// File: ApprovalsAuthentication.cs
// Authentication and authorization for AgentPlatform.ApprovalsHitl.Api (component-technical-
// specification.md section 22). Before this chunk the API resolved a tenant from a claim but never
// authenticated anyone, so every real request was rejected 401 (recorded in the chunk's
// reproduction). Two kinds of caller reach this API, and they are kept strictly apart:
//
//   USER tokens    - the same bearer tokens the Web API Gateway validates (Jwt:Issuer, Jwt:Audience,
//                    Jwt:SigningKeyBase64). The Gateway forwards the caller's own token, so the
//                    resolver identity is the validated "sub" claim - never a request body field.
//   SERVICE tokens - short-lived, tenant-scoped tokens the Agent Runner mints for itself
//                    (ServiceAuth:Issuer, ServiceAuth:Audience, ServiceAuth:SigningKeyBase64). They
//                    use a SEPARATE key and audience, so holding the Runner's signing material cannot
//                    mint a token the Gateway (or this API's user scheme) accepts, and a user token
//                    cannot satisfy a service-only endpoint.
//
// A policy scheme peeks at the (still unverified) audience claim ONLY to choose which of the two
// strict validators runs; the chosen validator then checks signature, issuer, audience and lifetime
// itself. A forged audience therefore buys nothing: it just routes the token to the validator that
// rejects it.
//
// build-identity-provider later moves both schemes onto its shared setup; this file is the seam.

namespace AgentPlatform.ApprovalsHitl.Api.Auth;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

/// <summary>Names of the two JWT validators and the scheme that picks between them.</summary>
public static class ApprovalsAuthSchemes
{
    /// <summary>The default scheme: forwards to <see cref="User"/> or <see cref="Service"/> by token audience.</summary>
    public const string Selector = "ApprovalsAuth";

    /// <summary>Validates a Gateway-issued user token.</summary>
    public const string User = "ApprovalsUserBearer";

    /// <summary>Validates a Runner-minted service token.</summary>
    public const string Service = "ApprovalsServiceBearer";
}

/// <summary>Named authorization policies of this API.</summary>
public static class ApprovalsAuthPolicies
{
    /// <summary>A validated user token with a usable "sub" claim; the resolver identity.</summary>
    public const string Caller = "ApprovalsCaller";

    /// <summary>A validated service token (task creation, cancellation cleanup); never a user.</summary>
    public const string Service = "ApprovalsService";
}

/// <summary>The claim names and values both sides of the service-token contract agree on.</summary>
public static class ApprovalsServiceClaims
{
    /// <summary>Claim marking a token as a service token.</summary>
    public const string TokenUse = "token_use";

    /// <summary>The value of <see cref="TokenUse"/> for a service token.</summary>
    public const string ServiceTokenUse = "service";
}

/// <summary>Validation settings for one token family.</summary>
public sealed class TokenValidationSettings
{
    /// <summary>Gets or sets the expected <c>iss</c>.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Gets or sets the expected <c>aud</c>.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Gets or sets the base64 HMAC key. Empty fails startup.</summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;
}

/// <summary>Registers the two JWT validators, the selector scheme and the two policies.</summary>
public static class ApprovalsAuthenticationExtensions
{
    /// <summary>Registers authentication and authorization for this API.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Supplies the <c>Jwt</c> (user) and <c>ServiceAuth</c> (service) sections.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind both settings sections; refuse to start if either signing key is missing or if the
    ///    two keys, audiences or issuers are equal (they must stay separate, see this file's header).
    /// 2. Register the two strict JwtBearer validators, with MapInboundClaims off so claim types stay
    ///    "sub"/"tenant_id" exactly as the Gateway and the Multi-Tenancy library expect.
    /// 3. Log authentication failures and denials (OWASP A09) without logging the token.
    /// 4. Register the selector as the default scheme and the two named policies.
    /// </remarks>
    public static IServiceCollection AddApprovalsAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var user = configuration.GetSection("Jwt").Get<TokenValidationSettings>() ?? new TokenValidationSettings();
        var service = configuration.GetSection("ServiceAuth").Get<TokenValidationSettings>() ?? new TokenValidationSettings();

        if (string.IsNullOrWhiteSpace(user.SigningKeyBase64) || string.IsNullOrWhiteSpace(service.SigningKeyBase64))
        {
            throw new InvalidOperationException(
                "Jwt:SigningKeyBase64 and ServiceAuth:SigningKeyBase64 must both be configured (environment variable or secrets manager) before this host starts.");
        }

        if (string.Equals(user.SigningKeyBase64, service.SigningKeyBase64, StringComparison.Ordinal)
            || string.Equals(user.Audience, service.Audience, StringComparison.Ordinal)
            || string.Equals(user.Issuer, service.Issuer, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The user-token and service-token keys, audiences and issuers must differ; a shared key would let a service token holder mint user tokens.");
        }

        services.AddAuthentication(ApprovalsAuthSchemes.Selector)
            .AddPolicyScheme(ApprovalsAuthSchemes.Selector, ApprovalsAuthSchemes.Selector, options =>
            {
                options.ForwardDefaultSelector = context => ChooseScheme(context, service.Audience);
            })
            .AddJwtBearer(ApprovalsAuthSchemes.User, options => Configure(options, user))
            .AddJwtBearer(ApprovalsAuthSchemes.Service, options => Configure(options, service));

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(ApprovalsAuthPolicies.Caller, p => p
                .AddAuthenticationSchemes(ApprovalsAuthSchemes.User)
                .RequireAuthenticatedUser()
                .RequireAssertion(ctx => TryGetCallerId(ctx.User, out _)))
            .AddPolicy(ApprovalsAuthPolicies.Service, p => p
                .AddAuthenticationSchemes(ApprovalsAuthSchemes.Service)
                .RequireAuthenticatedUser()
                .RequireClaim(ApprovalsServiceClaims.TokenUse, ApprovalsServiceClaims.ServiceTokenUse));

        return services;
    }

    /// <summary>Reads the validated caller's user id from the "sub" claim.</summary>
    /// <param name="principal">The authenticated principal.</param>
    /// <param name="userId">The parsed id.</param>
    /// <returns><see langword="true"/> when a valid GUID subject is present.</returns>
    public static bool TryGetCallerId(ClaimsPrincipal principal, out Guid userId)
    {
        var sub = principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        return Guid.TryParse(sub, out userId);
    }

    private static string ChooseScheme(HttpContext context, string serviceAudience)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var raw = header["Bearer ".Length..].Trim();
            var handler = new JwtSecurityTokenHandler();
            try
            {
                if (handler.CanReadToken(raw) && handler.ReadJwtToken(raw).Audiences.Contains(serviceAudience))
                {
                    return ApprovalsAuthSchemes.Service;
                }
            }
            catch (Exception)
            {
                // A three-segment string whose parts are not a JWT (CanReadToken only checks the shape) makes
                // ReadJwtToken throw. Choosing a scheme must never fail the request: fall through to the User
                // scheme, which rejects the token with a 401 like any other bad token.
            }
        }

        return ApprovalsAuthSchemes.User;
    }

    private static void Configure(JwtBearerOptions options, TokenValidationSettings settings)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = settings.Issuer,
            ValidateAudience = true,
            ValidAudience = settings.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(settings.SigningKeyBase64)),
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
        };
        options.Events = new JwtBearerEvents
        {
            OnAuthenticationFailed = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.ApprovalsHitl.Api.Auth");
                logger.LogWarning(
                    "Approvals API token rejected for {Method} {Path} from {RemoteIp}: {Reason}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress, context.Exception.GetType().Name);
                return Task.CompletedTask;
            },
            OnForbidden = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.ApprovalsHitl.Api.Auth");
                logger.LogWarning(
                    "Approvals API authorization denied for {Method} {Path}: subject {Subject}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.User.FindFirst("sub")?.Value ?? "(unknown)");
                return Task.CompletedTask;
            },
        };
    }
}
