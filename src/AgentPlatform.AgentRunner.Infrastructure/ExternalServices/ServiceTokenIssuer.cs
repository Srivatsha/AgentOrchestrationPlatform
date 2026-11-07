// File: ServiceTokenIssuer.cs
// Mints the short-lived, tenant-scoped SERVICE token the Agent Runner presents to the Approvals API
// (component-technical-specification.md section 22; this was the "disclosed gap" in
// HttpApprovalTaskServiceClient: the Runner had no way to authenticate, so every task creation was
// rejected 401).
//
// Security properties, each pinned by a test:
//  - A separate key and audience from the Gateway's user tokens (ServiceAuth:* vs Jwt:*). Holding
//    this key lets a caller mint a service token and nothing else: the Gateway and the Approvals API's
//    user scheme validate a different key, so it cannot be used to mint a user token.
//  - The audience marks it a service token; the Approvals API accepts it only on its service-only
//    routes (task creation, cancel-for-run) and refuses it on resolve, so it cannot resolve a task.
//  - Tenant-scoped: it carries exactly one tenant_id (the run's), never a wildcard.
//  - Short-lived (default 2 minutes) and minted per request, so a leaked token is nearly worthless.
// The token is never logged.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

/// <summary>Settings for the Runner's service token (configuration section <c>ServiceAuth</c>).</summary>
public sealed class ServiceAuthOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "ServiceAuth";

    /// <summary>Gets or sets the token issuer; must equal the Approvals API's ServiceAuth:Issuer.</summary>
    public string Issuer { get; set; } = "agentplatform-agent-runner";

    /// <summary>Gets or sets the token audience; must equal the Approvals API's ServiceAuth:Audience.</summary>
    public string Audience { get; set; } = "agentplatform-approvals-service";

    /// <summary>Gets or sets the base64 HMAC key, shared only with the Approvals API's service scheme.</summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;

    /// <summary>Gets or sets how long a minted token is valid. Must be positive; values above <see cref="ServiceTokenIssuer.MaxLifetime"/> (5 minutes) are clamped to it.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Mints tenant-scoped service tokens.</summary>
public sealed class ServiceTokenIssuer
{
    /// <summary>The claim marking a service token (matches the Approvals API's policy).</summary>
    public const string TokenUseClaim = "token_use";

    /// <summary>The value of <see cref="TokenUseClaim"/>.</summary>
    public const string ServiceTokenUse = "service";

    /// <summary>The longest a service token may live, whatever <see cref="ServiceAuthOptions.Lifetime"/> says.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);

    private readonly ServiceAuthOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the issuer.</summary>
    /// <param name="options">Service-auth settings.</param>
    /// <param name="timeProvider">Clock, injectable for tests.</param>
    public ServiceTokenIssuer(IOptions<ServiceAuthOptions> options, TimeProvider timeProvider)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    /// <summary>Mints a service token for one tenant.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <returns>The compact JWT.</returns>
    /// <exception cref="InvalidOperationException">No signing key is configured; the Runner refuses to sign with an implicit default.</exception>
    public string Mint(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A service token must be scoped to a real tenant.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(_options.SigningKeyBase64))
        {
            throw new InvalidOperationException("ServiceAuth:SigningKeyBase64 is not configured; the Runner cannot call the Approvals API.");
        }

        var key = new SymmetricSecurityKey(Convert.FromBase64String(_options.SigningKeyBase64));
        if (_options.Lifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("ServiceAuth:Lifetime must be positive; a service token that is already expired is a misconfiguration, not a default.");
        }

        // A leaked service token is only as dangerous as it is long-lived, so the lifetime is capped no matter what is configured.
        var lifetime = _options.Lifetime > MaxLifetime ? MaxLifetime : _options.Lifetime;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, "service:agent-runner"),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim(TokenUseClaim, ServiceTokenUse),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            },
            notBefore: now,
            expires: now.Add(lifetime),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

/// <summary>
/// The tenant the current Runner call is acting for, flowed with the async context so the HTTP
/// handler can mint a token for exactly that tenant without every client signature carrying it.
/// </summary>
public static class ServiceCallScope
{
    private static readonly AsyncLocal<Guid?> CurrentTenant = new();

    /// <summary>Gets the tenant of the current call, or null outside any scope.</summary>
    public static Guid? TenantId => CurrentTenant.Value;

    /// <summary>Begins a scope for one tenant; dispose to restore the previous one.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <returns>The scope to dispose.</returns>
    public static IDisposable ForTenant(Guid tenantId)
    {
        var previous = CurrentTenant.Value;
        CurrentTenant.Value = tenantId;
        return new Restore(previous);
    }

    private sealed class Restore : IDisposable
    {
        private readonly Guid? _previous;

        public Restore(Guid? previous) => _previous = previous;

        public void Dispose() => CurrentTenant.Value = _previous;
    }
}

/// <summary>Adds the tenant-scoped service token to every outbound Approvals API request.</summary>
public sealed class ServiceTokenHandler : DelegatingHandler
{
    private readonly ServiceTokenIssuer _issuer;

    /// <summary>Creates the handler.</summary>
    /// <param name="issuer">Mints the per-request token.</param>
    public ServiceTokenHandler(ServiceTokenIssuer issuer)
    {
        _issuer = issuer;
    }

    /// <inheritdoc />
    /// <remarks>Refuses to send a request outside a <see cref="ServiceCallScope"/>: an unscoped call has no tenant to bind the token to.</remarks>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var tenantId = ServiceCallScope.TenantId
            ?? throw new InvalidOperationException("An Approvals API call was made outside a ServiceCallScope; no tenant to scope the service token to.");

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _issuer.Mint(tenantId));
        return base.SendAsync(request, cancellationToken);
    }
}
