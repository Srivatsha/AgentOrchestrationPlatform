// File: BrokerAuthentication.cs
// The Credential Broker authenticates EVERY caller, app to app (build-connector-credentials; owner decision 2026-11-18, spec sections 11 and 20).
// Before this, the two routes authenticated nobody and relied on network isolation alone.
//
//   Token       a short-lived RS256 or ES256 service token (the Runner's private-key JWT: the Runner signs with the private key it holds in the
//               vault, the Broker holds only PUBLIC keys). The SAME Runner token family the Platform API accepts, but with the Broker's OWN
//               audience (ServiceAuth:Audience, default agentplatform-credential-broker; the Platform API's audience is refused at start-up), so
//               a token minted for one service is worthless at the other.
//   Validation  signature against the live public key set (ServicePublicKeySet: primary and secondary, from the Broker's secret store or
//               ServiceAuth:PublicKeyPem/Path), the algorithm allow-list (RS256, ES256; HS256 and "none" are refused), issuer, audience, expiry, a
//               lifetime cap (not-before to expiry at most MaxTokenLifetimeSeconds), token_use = service, client_id equal to sub, and a tenant_id
//               that is a non-empty GUID. A token whose "kid" names no listed key is refused: the resolver returns only the key with that id (a token with no
//               kid is tried against the listed keys, and must verify with one).
//   Mapping     client_id -> an ACTIVE row of tenancy.ServiceAccounts, and the route's svc.* permission in tenancy.ServiceAccountPermissions
//               (svc.credentials.lease for POST /credentials, svc.credentials.revoke for POST /credentials/revoke). Those tables, not the token, decide
//               what the caller may do. A USER token (different issuer, audience, key and algorithm) fails signature validation and is refused.
//   Outcomes    no, invalid or expired token: 401. A valid token whose account is unknown, inactive or lacks the permission: 403. Neither response
//               carries a detail beyond the standard challenge; the cause is logged (kind, method, path, remote address, exception TYPE; never a token).
//   Deny by default   the fallback authorization policy refuses every endpoint that does not declare a policy. There is no anonymous route, no
//               header or network-location bypass, and no /health endpoint that could leak anything. Swagger is mapped only in Development and
//               serves the schema only.
//
// Start-up fails (OWASP A02/A05) when ServiceAuth carries private or symmetric key material (a setting named like one, or a PEM holding PRIVATE KEY, or
// a key file holding one), when the issuer or audience is blank, when the audience equals the Platform API's, or when there is neither a configured
// public key nor a secret store to read it from.

namespace AgentPlatform.CredentialBroker.Api.Authentication;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.ServiceAuth;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

/// <summary>An authorization requirement: the caller's service account must hold one <c>svc.*</c> permission.</summary>
public sealed class ServicePermissionRequirement : IAuthorizationRequirement
{
    /// <summary>Creates the requirement.</summary>
    /// <param name="permissionCode">The required <c>svc.*</c> code.</param>
    public ServicePermissionRequirement(string permissionCode)
    {
        PermissionCode = permissionCode;
    }

    /// <summary>Gets the required permission code.</summary>
    public string PermissionCode { get; }
}

/// <summary>Satisfies <see cref="ServicePermissionRequirement"/> from tenancy.ServiceAccounts and tenancy.ServiceAccountPermissions.</summary>
public sealed class ServicePermissionHandler : AuthorizationHandler<ServicePermissionRequirement>
{
    private readonly IServicePrincipalReader _reader;

    /// <summary>Creates the handler.</summary>
    /// <param name="reader">The service-principal reader (scoped).</param>
    public ServicePermissionHandler(IServicePrincipalReader reader)
    {
        _reader = reader;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Take the client id from the validated token.
    /// 2. Succeed only when an ACTIVE service account with that client id holds the required code; anything else leaves the requirement unmet (403).
    /// 3. On success hand the account id to the audit caller context (HttpContext.Items) so every audit record of this request names the service account.
    /// </remarks>
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, ServicePermissionRequirement requirement)
    {
        var clientId = context.User.FindFirst(BrokerClaims.ClientId)?.Value;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return;
        }

        var standing = await _reader.GetStandingAsync(clientId, requirement.PermissionCode).ConfigureAwait(false);
        if (standing.Status == ServiceAccountStatus.Granted)
        {
            if (context.Resource is HttpContext http && standing.ServiceAccountId is { } accountId)
            {
                http.Items[AuditHttpItems.ServiceAccountId] = accountId;
            }

            context.Succeed(requirement);
        }
    }
}

/// <summary>Reads the authenticated caller out of the validated principal.</summary>
public static class BrokerCallerResolver
{
    /// <summary>Builds the <see cref="BrokerCaller"/> from the token claims the authentication already validated.</summary>
    /// <param name="user">The authenticated principal.</param>
    /// <returns>The caller: client id and token tenant.</returns>
    /// <exception cref="InvalidOperationException">A claim is missing or malformed (cannot happen for a token this host validated; a defensive fail-closed).</exception>
    public static BrokerCaller From(ClaimsPrincipal user)
    {
        var clientId = user.FindFirst(BrokerClaims.ClientId)?.Value;
        if (string.IsNullOrWhiteSpace(clientId) || !Guid.TryParse(user.FindFirst(BrokerClaims.TenantId)?.Value, out var tenant) || tenant == Guid.Empty)
        {
            throw new InvalidOperationException("The authenticated principal carries no usable client id and tenant.");
        }

        return new BrokerCaller(clientId, new TenantId(tenant));
    }
}

/// <summary>Registers the Broker's authentication and authorization.</summary>
public static class BrokerAuthenticationExtensions
{
    private static readonly string[] ForbiddenSettingFragments = { "private", "signingkey", "secret", "password" };

    /// <summary>Registers the service-token scheme, the two permission policies, the deny-by-default fallback and the key refresh.</summary>
    /// <param name="services">The service collection (the Broker's secret store must already be registered when the public key is not configured).</param>
    /// <param name="configuration">Supplies the <c>ServiceAuth</c> section.</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="InvalidOperationException">A start-up guard in this file's header fails.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind ServiceAuth and run the guards (ValidateConfiguration); the result is the configured public key text, or null to read it from the secret store.
    /// 2. Build the live public key set (empty and fail-closed until the store supplies one) and register it.
    /// 3. Register the JwtBearer scheme with strict validation (see ConfigureService), mapping inbound claims off.
    /// 4. Register the permission handler and the two policies, and the fallback policy that refuses anything undeclared.
    /// 5. Register the key refresher (reads the public key set from the secret store at start and on an interval).
    /// </remarks>
    public static IServiceCollection AddBrokerServiceAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(BrokerServiceAuthOptions.SectionName);
        var options = section.Get<BrokerServiceAuthOptions>() ?? new BrokerServiceAuthOptions();
        var storeRegistered = services.Any(d => d.ServiceType == typeof(ISecretStore));
        var pem = ValidateConfiguration(options, section, storeRegistered);

        var keys = pem is null ? ServicePublicKeySet.Empty() : new ServicePublicKeySet(pem);
        services.AddSingleton(options);
        services.AddSingleton(keys);
        services.AddSingleton<BrokerAuthFailureLimiter>(); // CC-F04: per-source budget of failed authentications

        services.AddAuthentication(BrokerAuthSchemes.Service)
            .AddJwtBearer(BrokerAuthSchemes.Service, jwt => ConfigureService(jwt, options, keys));

        services.AddScoped<IAuthorizationHandler, ServicePermissionHandler>();
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build())
            .AddPolicy(BrokerPolicies.Lease, policy => policy
                .AddAuthenticationSchemes(BrokerAuthSchemes.Service).RequireAuthenticatedUser().AddRequirements(new ServicePermissionRequirement(BrokerPermissions.Lease)))
            .AddPolicy(BrokerPolicies.Revoke, policy => policy
                .AddAuthenticationSchemes(BrokerAuthSchemes.Service).RequireAuthenticatedUser().AddRequirements(new ServicePermissionRequirement(BrokerPermissions.Revoke)))
            .AddPolicy(BrokerPolicies.Probe, policy => policy
                .AddAuthenticationSchemes(BrokerAuthSchemes.Service).RequireAuthenticatedUser().AddRequirements(new ServicePermissionRequirement(BrokerPermissions.Probe)));

        services.AddHostedService<BrokerKeySetRefresher>();
        return services;
    }

    /// <summary>Runs the start-up guards.</summary>
    /// <param name="options">The bound settings.</param>
    /// <param name="section">The raw section, scanned for private material.</param>
    /// <param name="secretStoreRegistered">Whether the Broker has a secret store to read the public key from.</param>
    /// <returns>The configured public key text, or null when the key comes from the secret store.</returns>
    /// <exception cref="InvalidOperationException">A guard fails.</exception>
    /// <remarks>
    /// Steps:
    /// 1. No setting under ServiceAuth may look like private or symmetric key material, and no PEM may contain a private key block.
    /// 2. Issuer and audience are required, and the audience must not be the Platform API's.
    /// 3. A key file must exist and hold a public key. With no configured key a secret store must exist (the key is then read from it).
    /// </remarks>
    public static string? ValidateConfiguration(BrokerServiceAuthOptions options, IConfigurationSection section, bool secretStoreRegistered)
    {
        foreach (var child in section.GetChildren())
        {
            if (string.IsNullOrWhiteSpace(child.Value)
                || child.Key.Equals(nameof(BrokerServiceAuthOptions.PublicKeyPem), StringComparison.OrdinalIgnoreCase)
                || child.Key.Equals(nameof(BrokerServiceAuthOptions.PublicKeyPath), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ForbiddenSettingFragments.Any(f => child.Key.Contains(f, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"ServiceAuth:{child.Key} looks like private or symmetric key material. The Credential Broker holds only the service PUBLIC key; it must never be able to mint a service token.");
            }
        }

        if (string.IsNullOrWhiteSpace(options.Issuer) || string.IsNullOrWhiteSpace(options.Audience))
        {
            throw new InvalidOperationException("ServiceAuth:Issuer and ServiceAuth:Audience must both be configured.");
        }

        if (string.Equals(options.Audience, BrokerServiceAuthOptions.DefaultPlatformApiAudience, StringComparison.Ordinal)
            || (!string.IsNullOrWhiteSpace(options.PlatformApiAudience) && string.Equals(options.Audience, options.PlatformApiAudience, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("ServiceAuth:Audience must be the Credential Broker's own audience, not the Platform API's; a token minted for one service must never be valid at the other.");
        }

        if (options.MaxTokenLifetimeSeconds <= 0)
        {
            throw new InvalidOperationException("ServiceAuth:MaxTokenLifetimeSeconds must be positive.");
        }

        var pem = options.PublicKeyPem;
        if (string.IsNullOrWhiteSpace(pem) && !string.IsNullOrWhiteSpace(options.PublicKeyPath))
        {
            if (!File.Exists(options.PublicKeyPath))
            {
                throw new InvalidOperationException("ServiceAuth:PublicKeyPath does not name an existing file.");
            }

            pem = File.ReadAllText(options.PublicKeyPath);
        }

        if (string.IsNullOrWhiteSpace(pem))
        {
            return secretStoreRegistered
                ? null
                : throw new InvalidOperationException("ServiceAuth:PublicKeyPem (or ServiceAuth:PublicKeyPath) is not configured and the Broker has no secret store to read the Runner's public key from.");
        }

        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The service key configuration contains private key material. Configure the PUBLIC key only; the Credential Broker must be unable to mint service tokens.");
        }

        return pem;
    }

    /// <summary>Configures the strict service-token validator and its security logging.</summary>
    /// <param name="jwt">The JwtBearer options.</param>
    /// <param name="options">The settings.</param>
    /// <param name="keys">The live public key set.</param>
    /// <remarks>
    /// Steps:
    /// 1. Validate signature, issuer, audience and lifetime; allow only RS256 and ES256; require a signed token.
    /// 2. Resolve signing keys by the token's kid against the live set: a token naming a kid that no listed key has gets NO key and fails (an unknown
    ///    kid is refused). A token with no kid (the Runner signing with a configured plain key) is tried against every listed key; it still has to
    ///    verify with one of them, so this admits nothing the key set does not already trust.
    /// 3. After signature validation require token_use=service, client_id equal to sub, a GUID tenant_id, and the lifetime cap.
    /// 4. Log every failure, challenge and refusal without any token text.
    /// </remarks>
    private static void ConfigureService(JwtBearerOptions jwt, BrokerServiceAuthOptions options, ServicePublicKeySet keys)
    {
        jwt.MapInboundClaims = false;
        jwt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            IssuerSigningKeyResolver = (_, _, kid, _) =>
                string.IsNullOrEmpty(kid) ? keys.Keys : keys.Keys.Where(k => string.Equals(k.KeyId, kid, StringComparison.Ordinal)).ToList(),
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = new[] { SecurityAlgorithms.RsaSha256, SecurityAlgorithms.EcdsaSha256 },
        };
        jwt.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var identity = context.Principal?.Identities.FirstOrDefault();
                var failure = identity is null ? "No identity." : CheckClaims(identity, context.SecurityToken, options);
                if (failure is not null)
                {
                    context.Fail(failure);
                }

                return Task.CompletedTask;
            },
            OnAuthenticationFailed = async context =>
            {
                // CC-F04: a source over its failure budget does no audit and log work; the challenge that follows answers 429.
                if (!SpendFailurePermit(context.HttpContext))
                {
                    context.HttpContext.Items[ThrottledKey] = true;
                    context.HttpContext.Items[AuditedKey] = true;
                    return;
                }

                Logger(context.HttpContext).LogWarning(
                    "Service token rejected for {Method} {Path} from {RemoteIp}: {Reason}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress, context.Exception.GetType().Name);
                context.HttpContext.Items[AuditedKey] = true;
                await AuditFailureAsync(context.HttpContext, ClassifyFailure(context.Request, context.Exception, options)).ConfigureAwait(false);
            },
            OnChallenge = async context =>
            {
                // A source over its failure budget (decided by OnAuthenticationFailed, or here for a request with no token) is answered 429 with no further work.
                if (context.HttpContext.Items.ContainsKey(ThrottledKey)
                    || (!context.HttpContext.Items.ContainsKey(AuditedKey) && !SpendFailurePermit(context.HttpContext)))
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                    context.Response.Headers.RetryAfter = context.HttpContext.RequestServices.GetRequiredService<BrokerAuthFailureLimiter>().WindowSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return;
                }

                Logger(context.HttpContext).LogWarning(
                    "Unauthenticated request challenged for {Method} {Path} from {RemoteIp}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress);

                // A challenge that follows a failed token was audited by OnAuthenticationFailed already; this one is a request that sent no usable token.
                if (!context.HttpContext.Items.ContainsKey(AuditedKey))
                {
                    context.HttpContext.Items[AuditedKey] = true;
                    await AuditFailureAsync(context.HttpContext, BrokerAuthFailureReason.TokenMissing).ConfigureAwait(false);
                }
            },
            OnForbidden = async context =>
            {
                var clientId = context.HttpContext.User.FindFirst(BrokerClaims.ClientId)?.Value;
                Logger(context.HttpContext).LogWarning(
                    "Authorization denied for {Method} {Path}: service client {ClientId} does not hold the required permission.",
                    context.Request.Method, context.Request.Path, clientId ?? "(unknown)");
                context.HttpContext.Items[AuditedKey] = true;
                await AuditFailureAsync(context.HttpContext, await ClassifyForbiddenAsync(context.HttpContext, clientId).ConfigureAwait(false)).ConfigureAwait(false);
            },
        };
    }

    /// <summary>The HttpContext.Items key that marks a request whose source is over its failed-authentication budget (answered 429, nothing audited or logged).</summary>
    private const string ThrottledKey = "broker.auth.throttled";

    /// <summary>Spends one failed-authentication permit for the request's connection address.</summary>
    /// <param name="http">The request.</param>
    /// <returns>True while within budget.</returns>
    private static bool SpendFailurePermit(HttpContext http) =>
        http.RequestServices.GetRequiredService<BrokerAuthFailureLimiter>().TryAcquire(http.Connection.RemoteIpAddress?.ToString());

    /// <summary>The HttpContext.Items key that marks a request whose authentication failure was already audited (so a challenge does not write a second row).</summary>
    private const string AuditedKey = "broker.auth.audited";

    /// <summary>Writes the authentication-failure audit event; never throws (a denial is always returned).</summary>
    /// <param name="http">The request.</param>
    /// <param name="reason">The classified reason.</param>
    private static async Task AuditFailureAsync(HttpContext http, BrokerAuthFailureReason reason)
    {
        try
        {
            var trail = http.RequestServices.GetRequiredService<IBrokerAuditTrail>();
            await trail.RecordAuthFailureAsync(reason, http.Request.Method, http.Request.Path.Value ?? string.Empty, http.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger(http).LogError("A broker authentication failure could not be audited ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>Gives a failed token its audit reason code.</summary>
    /// <param name="request">The request (its bearer token is peeked at, never logged).</param>
    /// <param name="failure">The validation failure.</param>
    /// <param name="options">The settings (the expected issuer).</param>
    /// <returns>UserToken for a token that is not a service token, TokenExpired, WrongAudience, otherwise TokenInvalid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the bearer token's UNVERIFIED payload (classification only; nothing is trusted from it): a readable token whose token_use is not "service" is a UserToken.
    /// 2. Otherwise the validation exception decides: expired lifetime, wrong audience, or anything else (TokenInvalid).
    /// </remarks>
    private static BrokerAuthFailureReason ClassifyFailure(HttpRequest request, Exception failure, BrokerServiceAuthOptions options)
    {
        _ = options;
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var peeked = new JsonWebTokenHandler().ReadJsonWebToken(header["Bearer ".Length..].Trim());
                if (!peeked.TryGetPayloadValue<string>(BrokerClaims.TokenUse, out var use) || !string.Equals(use, BrokerClaims.ServiceTokenUse, StringComparison.Ordinal))
                {
                    return BrokerAuthFailureReason.UserToken;
                }
            }
            catch (Exception)
            {
                return BrokerAuthFailureReason.TokenInvalid;
            }
        }

        return failure switch
        {
            SecurityTokenExpiredException => BrokerAuthFailureReason.TokenExpired,
            SecurityTokenInvalidAudienceException => BrokerAuthFailureReason.WrongAudience,
            _ => BrokerAuthFailureReason.TokenInvalid,
        };
    }

    /// <summary>Gives a 403 its audit reason code from the service account's standing for the route's permission.</summary>
    /// <param name="http">The request.</param>
    /// <param name="clientId">The validated client id.</param>
    /// <returns>AccountUnknown, AccountInactive or PermissionMissing.</returns>
    private static async Task<BrokerAuthFailureReason> ClassifyForbiddenAsync(HttpContext http, string? clientId)
    {
        var policy = http.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>()?.Policy;
        var permission = policy == BrokerPolicies.Revoke ? BrokerPermissions.Revoke : policy == BrokerPolicies.Probe ? BrokerPermissions.Probe : BrokerPermissions.Lease;
        if (string.IsNullOrWhiteSpace(clientId))
        {
            return BrokerAuthFailureReason.AccountUnknown;
        }

        var standing = await http.RequestServices.GetRequiredService<IServicePrincipalReader>().GetStandingAsync(clientId, permission, http.RequestAborted).ConfigureAwait(false);
        return standing.Status switch
        {
            ServiceAccountStatus.Unknown => BrokerAuthFailureReason.AccountUnknown,
            ServiceAccountStatus.Inactive => BrokerAuthFailureReason.AccountInactive,
            _ => BrokerAuthFailureReason.PermissionMissing,
        };
    }

    /// <summary>Checks the claims and lifetime cap of a signature-valid token.</summary>
    /// <param name="identity">The token's identity.</param>
    /// <param name="token">The validated security token (JsonWebToken or JwtSecurityToken).</param>
    /// <param name="options">The settings (lifetime cap).</param>
    /// <returns>A short failure text, or null when the token is acceptable.</returns>
    private static string? CheckClaims(ClaimsIdentity identity, SecurityToken token, BrokerServiceAuthOptions options)
    {
        if (identity.FindFirst(BrokerClaims.TokenUse)?.Value != BrokerClaims.ServiceTokenUse)
        {
            return "Not a service token.";
        }

        var clientId = identity.FindFirst(BrokerClaims.ClientId)?.Value;
        if (string.IsNullOrWhiteSpace(clientId) || !string.Equals(identity.FindFirst(BrokerClaims.Subject)?.Value, clientId, StringComparison.Ordinal))
        {
            return "Client id missing or not equal to the subject.";
        }

        if (!Guid.TryParse(identity.FindFirst(BrokerClaims.TenantId)?.Value, out var tenant) || tenant == Guid.Empty)
        {
            return "Tenant claim missing or malformed.";
        }

        DateTime notBefore;
        DateTime expires;
        switch (token)
        {
            case JsonWebToken jwt:
                notBefore = jwt.ValidFrom != DateTime.MinValue ? jwt.ValidFrom : jwt.IssuedAt;
                expires = jwt.ValidTo;
                break;
            case JwtSecurityToken legacy:
                notBefore = legacy.ValidFrom != DateTime.MinValue ? legacy.ValidFrom : legacy.IssuedAt;
                expires = legacy.ValidTo;
                break;
            default:
                return "Unsupported token type.";
        }

        if (notBefore == DateTime.MinValue || expires == DateTime.MinValue || expires - notBefore > TimeSpan.FromSeconds(options.MaxTokenLifetimeSeconds))
        {
            return "Token lifetime is missing or longer than allowed.";
        }

        return null;
    }

    private static ILogger Logger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentPlatform.CredentialBroker.Security");
}

/// <summary>
/// Keeps the Broker's live public key set in step with its secret store (service-auth/runner-public-key under the Broker's own path prefix): read at
/// start, before the host serves, and re-read on an interval. A refreshed set replaces the live one only when it loads (public RSA 2048+ or P-256, no
/// private material) and passes the shared change policy (no regression, no unannounced activation or drop); otherwise the last good set stays in use.
/// A store without that secret leaves the configured key (or the empty, fail-closed set) as it is. Nothing here logs a key, an id or a path.
/// </summary>
public sealed class BrokerKeySetRefresher : BackgroundService
{
    private readonly ServicePublicKeySet _keys;
    private readonly BrokerServiceAuthOptions _options;
    private readonly ISecretStore? _store;
    private readonly ILogger<BrokerKeySetRefresher> _logger;
    private readonly ISecretAuditSink? _audit;
    private SecretPemKeySet? _last;
    private string? _lastRefusedVersion;

    /// <summary>Creates the refresher.</summary>
    /// <param name="keys">The live public key set.</param>
    /// <param name="options">The settings (refresh interval).</param>
    /// <param name="logger">The logger (outcomes and exception type names only).</param>
    /// <param name="store">The Broker's secret store, when it has one.</param>
    /// <param name="audit">The optional audit sink: an accepted new key set and a refused one are reported by secret NAME and fixed reason (a refusal once per version).</param>
    public BrokerKeySetRefresher(ServicePublicKeySet keys, BrokerServiceAuthOptions options, ILogger<BrokerKeySetRefresher> logger, ISecretStore? store = null, ISecretAuditSink? audit = null)
    {
        _audit = audit;
        _keys = keys;
        _options = options;
        _logger = logger;
        _store = store;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: read the key set once before the base class starts the loop, so the first request already has its keys.</remarks>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await RefreshOnceAsync(cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: when a store exists and the interval is positive, refresh on every tick until the host stops.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_store is null || _options.KeyRefreshSeconds <= 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.KeyRefreshSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await RefreshOnceAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Host shutdown.
        }
    }

    /// <summary>Reports a refusal to the audit sink once per refused version (the refresh repeats on an interval).</summary>
    /// <param name="version">The refused version label (compared only; never reported).</param>
    /// <param name="reasonCode">The fixed reason code.</param>
    private void ReportRefusal(string version, string reasonCode)
    {
        if (_lastRefusedVersion == version)
        {
            return;
        }

        _lastRefusedVersion = version;
        Report(SecretAuditKind.RefreshRefused, reasonCode);
    }

    /// <summary>Reports one event for the Runner public key by its logical name; a sink failure is swallowed.</summary>
    /// <param name="kind">What happened.</param>
    /// <param name="reasonCode">The reason code for a refusal.</param>
    private void Report(SecretAuditKind kind, string? reasonCode)
    {
        try
        {
            _audit?.Record(new SecretAuditEvent(kind, SecretNames.RunnerPublicKey.Value, reasonCode));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("The secret audit sink failed ({Failure}).", ex.GetType().Name);
        }
    }

    /// <summary>Reads the public key set from the store and applies it when acceptable.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing without a store. Read service-auth/runner-public-key; a missing secret keeps what is configured.
    /// 2. Parse it as a PEM key set; refuse an unparsable or unloadable set (a private key, the wrong key type).
    /// 3. Refuse a set the change policy rejects against the last accepted one; otherwise apply it and remember it.
    /// </remarks>
    public async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            var value = await _store.GetAsync(SecretNames.RunnerPublicKey, cancellationToken).ConfigureAwait(false);
            var set = SecretPemKeySet.Parse(value.Reveal(), value.Version);
            if (!ServicePublicKeySet.CanLoad(set))
            {
                _logger.LogWarning("The service public key set in the secret store cannot be loaded; the previous keys stay in use.");
                ReportRefusal(set.Version, "CannotLoad");
                return;
            }

            var refusal = KeySetChangePolicy.Evaluate(_last, set);
            if (refusal != KeySetRefusal.None)
            {
                _logger.LogWarning("A refreshed service public key set was refused ({Refusal}); the previous keys stay in use.", refusal);
                ReportRefusal(set.Version, refusal.ToString());
                return;
            }

            _keys.Apply(set);
            var changed = _last is null || _last.Version != set.Version;
            _last = set;
            _lastRefusedVersion = null;
            if (changed)
            {
                Report(SecretAuditKind.RefreshAccepted, null);
            }
        }
        catch (SecretNotFoundException)
        {
            _logger.LogDebug("No service public key set in the Broker's secret store; the configured key (if any) stays in use.");
        }
        catch (Exception ex) when (ex is SecretException or InvalidOperationException)
        {
            _logger.LogWarning("The service public key set could not be refreshed ({Failure}); the previous keys stay in use.", ex.GetType().Name);
        }
    }
}
