// File: PlatformAuthentication.cs
// The Platform API's ONE authentication setup (build-platform-api-consolidation; spec section 20):
//
//   USER scheme    - today's dev issuer, symmetric (Jwt:Issuer, Jwt:Audience, Jwt:SigningKeyBase64), unchanged. Keycloak
//                    later replaces the issuer behind the same seam.
//   SERVICE scheme - ASYMMETRIC tokens only (RS256 or ES256, allow-listed), validated with a PUBLIC key
//                    (ServiceAuth:PublicKeyPem, or ServiceAuth:PublicKeyPath to a PEM file) and a separate issuer and
//                    audience. The Platform API therefore can validate a service token but can never mint one: only the
//                    Agent Runner holds the private key.
//
// Both validators accept every key of a live key set (VerificationKeySets.cs: primary and secondary, swapped without a restart, VS-15).
//
// A policy scheme peeks at the still-unverified issuer and audience ONLY to choose which strict validator runs; the
// chosen validator then checks signature, algorithm, issuer, audience and lifetime itself, so a forged audience just
// routes the token to the validator that rejects it. Each scheme stamps the principal kind claim after stripping any
// claim of that name the token carried, so the kind comes from the scheme, never from the token body.
//
// Startup fails (OWASP A02/A05) when
//   - the service configuration carries ANY private key material (a PEM containing PRIVATE KEY, a Private* setting,
//     a SigningKey* setting, or a key file holding a private key), or has no public key;
//   - the service and user issuer, audience or key coincide;
//   - the user signing key is missing.
//
// build-platform-audit (threat note T2): a rejected token stashes its fixed reason code (TokenExpired, WrongAudience, WrongIssuer,
// TokenSignatureInvalid, TokenInvalid, NotServiceToken) in the request items; the request audit middleware writes the coalesced 401 row.

namespace AgentPlatform.PlatformApi.Security.Authentication;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.PlatformApi.Security.Principals;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

/// <summary>Names of the two validators and the selector.</summary>
public static class PlatformAuthSchemes
{
    /// <summary>The default scheme: forwards to <see cref="User"/> or <see cref="Service"/>.</summary>
    public const string Selector = "PlatformAuth";

    /// <summary>Validates a user token (symmetric dev issuer).</summary>
    public const string User = "PlatformUserBearer";

    /// <summary>Validates a service token (asymmetric, public key only).</summary>
    public const string Service = "PlatformServiceBearer";
}

/// <summary>User token validation settings (configuration section <c>Jwt</c>).</summary>
public sealed class UserTokenOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Jwt";

    /// <summary>Gets or sets the expected issuer.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Gets or sets the expected audience.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Gets or sets the base64 HMAC key.</summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;
}

/// <summary>Service token validation settings (configuration section <c>ServiceAuth</c>). Public key material only.</summary>
public sealed class ServiceTokenOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "ServiceAuth";

    /// <summary>Gets or sets the expected issuer.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Gets or sets the expected audience.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Gets or sets the public key as PEM text (SubjectPublicKeyInfo). Wins over <see cref="PublicKeyPath"/> when both are set.</summary>
    public string PublicKeyPem { get; set; } = string.Empty;

    /// <summary>Gets or sets the path of a PEM file holding the public key.</summary>
    public string PublicKeyPath { get; set; } = string.Empty;
}

/// <summary>Registers the user and service schemes, the selector, and the deny-by-default fallback policy.</summary>
public static class PlatformAuthenticationExtensions
{
    private static readonly string[] ForbiddenServiceSettingFragments = { "private", "signingkey", "secret", "password" };

    /// <summary>Registers authentication for the Platform API.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Supplies the <c>Jwt</c> and <c>ServiceAuth</c> sections.</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="InvalidOperationException">Any startup guard in this file's header fails.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind both sections and run the startup guards (see ValidateConfiguration).
    /// 2. Build the service public key (RSA or EC) and pick its single allowed algorithm.
    /// 3. Register the two strict JwtBearer validators with MapInboundClaims off (claims stay "sub" and "tenant_id").
    /// 4. Register the selector as the default scheme.
    /// 5. Register the deny-by-default fallback policy: an endpoint that declares nothing is refused for everyone.
    /// </remarks>
    public static IServiceCollection AddPlatformAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var user = configuration.GetSection(UserTokenOptions.SectionName).Get<UserTokenOptions>() ?? new UserTokenOptions();
        var service = configuration.GetSection(ServiceTokenOptions.SectionName).Get<ServiceTokenOptions>() ?? new ServiceTokenOptions();
        var publicPem = ValidateConfiguration(user, service, configuration.GetSection(ServiceTokenOptions.SectionName));
        var userKeys = new UserSigningKeys(user.SigningKeyBase64);
        var serviceKeys = new ServiceVerificationKeys(publicPem);
        services.AddSingleton(userKeys);
        services.AddSingleton(serviceKeys);

        services.AddAuthentication(PlatformAuthSchemes.Selector)
            .AddPolicyScheme(PlatformAuthSchemes.Selector, PlatformAuthSchemes.Selector, options =>
            {
                options.ForwardDefaultSelector = context => ChooseScheme(context, service);
            })
            .AddJwtBearer(PlatformAuthSchemes.User, options => ConfigureUser(options, user, userKeys))
            .AddJwtBearer(PlatformAuthSchemes.Service, options => ConfigureService(options, service, serviceKeys));

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build());

        return services;
    }

    /// <summary>Runs the startup guards.</summary>
    /// <param name="user">The user token settings.</param>
    /// <param name="service">The service token settings.</param>
    /// <param name="serviceSection">The raw service configuration section, scanned for private material.</param>
    /// <returns>The service public key PEM text.</returns>
    /// <exception cref="InvalidOperationException">A guard fails.</exception>
    /// <remarks>
    /// Steps:
    /// 1. The user key must exist.
    /// 2. No setting under ServiceAuth may look like private key material, and no PEM may contain a private key block.
    /// 3. A public key must be supplied (inline or by file); a file that holds a private key is refused.
    /// 4. Issuer, audience and key material must differ between the user and service configuration.
    /// </remarks>
    public static string ValidateConfiguration(UserTokenOptions user, ServiceTokenOptions service, IConfigurationSection serviceSection)
    {
        if (string.IsNullOrWhiteSpace(user.SigningKeyBase64))
        {
            throw new InvalidOperationException("Jwt:SigningKeyBase64 is not configured. Set it via an environment variable or secrets manager before this host starts.");
        }

        foreach (var child in serviceSection.GetChildren())
        {
            var key = child.Key;
            if (string.IsNullOrWhiteSpace(child.Value) || key.Equals(nameof(ServiceTokenOptions.PublicKeyPem), StringComparison.OrdinalIgnoreCase)
                || key.Equals(nameof(ServiceTokenOptions.PublicKeyPath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ForbiddenServiceSettingFragments.Any(f => key.Contains(f, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"ServiceAuth:{key} looks like private or symmetric key material. The Platform API holds only the service PUBLIC key (ServiceAuth:PublicKeyPem or ServiceAuth:PublicKeyPath); it must never be able to mint a service token.");
            }
        }

        var pem = service.PublicKeyPem;
        if (string.IsNullOrWhiteSpace(pem) && !string.IsNullOrWhiteSpace(service.PublicKeyPath))
        {
            if (!File.Exists(service.PublicKeyPath))
            {
                throw new InvalidOperationException("ServiceAuth:PublicKeyPath does not name an existing file.");
            }

            pem = File.ReadAllText(service.PublicKeyPath);
        }

        if (string.IsNullOrWhiteSpace(pem))
        {
            throw new InvalidOperationException("ServiceAuth:PublicKeyPem (or ServiceAuth:PublicKeyPath) is not configured; the service scheme needs the Runner's public key.");
        }

        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The service key configuration contains private key material. Configure the PUBLIC key only; the Platform API must be unable to mint service tokens.");
        }

        if (string.IsNullOrWhiteSpace(service.Issuer) || string.IsNullOrWhiteSpace(service.Audience))
        {
            throw new InvalidOperationException("ServiceAuth:Issuer and ServiceAuth:Audience must both be configured.");
        }

        if (string.Equals(user.Issuer, service.Issuer, StringComparison.Ordinal)
            || string.Equals(user.Audience, service.Audience, StringComparison.Ordinal)
            || string.Equals(user.SigningKeyBase64.Trim(), pem.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The user-token and service-token issuers, audiences and keys must all differ; shared material would let one token family stand in for the other.");
        }

        return pem;
    }

    /// <summary>Builds the validation key and its single allowed algorithm from a public PEM.</summary>
    /// <param name="pem">The public key PEM.</param>
    /// <returns>The key and algorithm (RS256 for RSA, ES256 for P-256).</returns>
    /// <exception cref="InvalidOperationException">The PEM is not a usable RSA (2048 bits or more) or P-256 public key.</exception>
    public static (SecurityKey Key, string Algorithm) LoadPublicKey(string pem) => AgentPlatform.ServiceAuth.ServicePublicKeyLoader.LoadPublicKey(pem);

    /// <summary>Picks the bearer scheme for a request by peeking (without validating) at its token: the service scheme when the token names the service
    /// audience or issuer, otherwise the user scheme. The chosen scheme then validates the token fully; peeking decides nothing about trust.</summary>
    /// <param name="context">The request.</param>
    /// <param name="service">The service token settings (audience and issuer).</param>
    /// <returns>The scheme name.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the Authorization header; without a bearer token use the user scheme (it answers 401 TokenMissing).
    /// 2. Parse the token without validation; a service audience or issuer selects the service scheme.
    /// 3. A string that is not a JWT never fails the request here: fall through to the user scheme, which rejects it with 401.
    /// </remarks>
    private static string ChooseScheme(HttpContext context, ServiceTokenOptions service)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var raw = header["Bearer ".Length..].Trim();
            var handler = new JwtSecurityTokenHandler();
            try
            {
                if (handler.CanReadToken(raw))
                {
                    var token = handler.ReadJwtToken(raw);
                    if (token.Audiences.Contains(service.Audience) || string.Equals(token.Issuer, service.Issuer, StringComparison.Ordinal))
                    {
                        return PlatformAuthSchemes.Service;
                    }
                }
            }
            catch (Exception)
            {
                // A three-segment string that is not a JWT makes ReadJwtToken throw. Choosing a scheme must never fail the
                // request: fall through to the user scheme, which rejects the token with a 401 like any other bad token.
            }
        }

        return PlatformAuthSchemes.User;
    }

    /// <summary>Configures the USER bearer scheme: issuer, audience, the live signing key set, lifetime and the one allowed algorithm, plus its events.</summary>
    /// <param name="options">The scheme options.</param>
    /// <param name="user">The user token settings.</param>
    /// <param name="keys">The live user signing key set (primary and secondary; swapped without a restart).</param>
    /// <remarks>Steps: keep claim types as issued; validate issuer, audience, signing key (from the live set), lifetime (30 s skew) and HS256 only;
    /// attach the events that stamp the user principal kind and stash 401 reasons for the audit.</remarks>
    private static void ConfigureUser(JwtBearerOptions options, UserTokenOptions user, UserSigningKeys keys)
    {
        // Claim types stay exactly as issued ("sub", "tenant_id"): the Multi-Tenancy library reads "tenant_id" literally.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = user.Issuer,
            ValidateAudience = true,
            ValidAudience = user.Audience,
            ValidateIssuerSigningKey = true,

            // Every key in the live set validates (primary and secondary); a key that is not listed does not. The set is swapped without a restart.
            IssuerSigningKeyResolver = (_, _, _, _) => keys.VerificationKeys,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
        };
        options.Events = BuildEvents(PlatformClaims.KindUser, requireServiceTokenUse: false);
    }

    /// <summary>Configures the SERVICE bearer scheme: issuer, audience, the live public key set, lifetime and the asymmetric algorithm allow-list, plus its events.</summary>
    /// <param name="options">The scheme options.</param>
    /// <param name="service">The service token settings.</param>
    /// <param name="keys">The live service verification key set (public keys only).</param>
    /// <remarks>Steps: keep claim types as issued; validate issuer, audience, signing key (from the live set), lifetime (30 s skew) and RS256 or ES256
    /// only (never HMAC or none); attach the events that require token_use=service, stamp the service principal kind and stash 401 reasons.</remarks>
    private static void ConfigureService(JwtBearerOptions options, ServiceTokenOptions service, ServiceVerificationKeys keys)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = service.Issuer,
            ValidateAudience = true,
            ValidAudience = service.Audience,
            ValidateIssuerSigningKey = true,

            // Every public key in the live set validates (primary and secondary). The algorithms stay an asymmetric allow-list; an RSA key can not
            // verify ES256 or the other way round, and HMAC or "none" are never allowed.
            IssuerSigningKeyResolver = (_, _, _, _) => keys.Keys,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256 },
        };
        options.Events = BuildEvents(PlatformClaims.KindService, requireServiceTokenUse: true);
    }

    /// <summary>Gives a token validation failure its fixed audit reason code (the Broker's vocabulary).</summary>
    /// <param name="failure">The validation exception.</param>
    /// <returns>TokenExpired, WrongAudience, WrongIssuer, TokenSignatureInvalid or TokenInvalid.</returns>
    internal static string ClassifyFailure(Exception failure) => failure switch
    {
        SecurityTokenExpiredException => "TokenExpired",
        SecurityTokenInvalidAudienceException => "WrongAudience",
        SecurityTokenInvalidIssuerException => "WrongIssuer",
        SecurityTokenSignatureKeyNotFoundException or SecurityTokenInvalidSignatureException => "TokenSignatureInvalid",
        _ => "TokenInvalid",
    };

    /// <summary>Builds the bearer events of one scheme: principal-kind stamping on success, and logging plus audit reason stashing on failure.</summary>
    /// <param name="kind">The principal kind this scheme stamps (user or service).</param>
    /// <param name="requireServiceTokenUse">Whether the token must carry token_use=service (the service scheme).</param>
    /// <returns>The events.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Token validated: drop any principal-kind claim the token carried, refuse a service-scheme token without token_use=service (reason NotServiceToken),
    ///    then stamp the scheme's kind.
    /// 2. Authentication failed: stash the fixed reason code (ClassifyFailure) for the coalesced 401 audit row and log a warning (exception type only).
    /// 3. Challenge and forbidden: log a warning with method, path and remote address (never the token).
    /// </remarks>
    private static JwtBearerEvents BuildEvents(string kind, bool requireServiceTokenUse) => new()
    {
        OnTokenValidated = context =>
        {
            var identity = context.Principal?.Identities.FirstOrDefault();
            if (identity is null)
            {
                context.Fail("No identity.");
                return Task.CompletedTask;
            }

            // The kind is decided by the validating scheme; a claim of that name inside the token is discarded.
            foreach (var stale in identity.FindAll(PlatformClaims.PrincipalKind).ToList())
            {
                identity.RemoveClaim(stale);
            }

            if (requireServiceTokenUse && identity.FindFirst(PlatformClaims.TokenUse)?.Value != PlatformClaims.ServiceTokenUse)
            {
                context.HttpContext.StashAccessFailure("NotServiceToken");
                context.Fail("Not a service token.");
                return Task.CompletedTask;
            }

            identity.AddClaim(new Claim(PlatformClaims.PrincipalKind, kind));
            return Task.CompletedTask;
        },
        OnAuthenticationFailed = context =>
        {
            // build-platform-audit (T2): the reason of the 401 that follows, for the coalesced access.authentication.failed row.
            context.HttpContext.StashAccessFailure(ClassifyFailure(context.Exception));
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.PlatformApi.Security");
            logger.LogWarning(
                "{Kind} token rejected for {Method} {Path} from {RemoteIp}: {Reason}.",
                kind, context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress, context.Exception.GetType().Name);
            return Task.CompletedTask;
        },
        OnChallenge = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.PlatformApi.Security");
            logger.LogWarning(
                "Unauthenticated request challenged for {Method} {Path} from {RemoteIp}: {Error}.",
                context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress, context.ErrorDescription);
            return Task.CompletedTask;
        },
        OnForbidden = context =>
        {
            var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.PlatformApi.Security");
            logger.LogWarning(
                "Authorization denied for {Method} {Path}: subject {Subject} ({Kind}) does not satisfy the required policy.",
                context.Request.Method, context.Request.Path, context.HttpContext.User.FindFirst("sub")?.Value ?? "(unknown)", kind);
            return Task.CompletedTask;
        },
    };
}
