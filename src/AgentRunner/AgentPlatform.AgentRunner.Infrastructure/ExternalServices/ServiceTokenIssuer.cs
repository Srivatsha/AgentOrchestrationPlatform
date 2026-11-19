// File: ServiceTokenIssuer.cs
// Mints the short-lived, tenant-scoped SERVICE token the Agent Runner presents to the Platform API's internal routes
// (component-technical-specification.md sections 20 and 22; build-platform-api-consolidation).
//
// ASYMMETRIC: the token is signed RS256 with a PRIVATE key that only the Runner holds. The Platform API holds only the
// matching PUBLIC key, so it can validate a service token but can never mint one (this keeps the old rule "the service
// token key is never deployed to the Gateway" true after the Gateway, Registry and Approvals became one host).
//
// Security properties, each pinned by a test:
//  - A separate issuer and audience (ServiceAuth:*) from the user tokens, and an asymmetric key where the user tokens use
//    a symmetric one, so a service token can never validate as a user token or the reverse.
//  - The claims name the registered service account (client_id and sub = ServiceAuth:ClientId, "agent-runner"); the
//    Platform API maps that client id to a row in tenancy.ServiceAccounts, whose service permission set (not the token)
//    decides what the Runner may do. Holding a valid token for an unregistered or inactive client is worthless.
//  - Tenant-scoped: it carries exactly one acting tenant_id (the run's), never a wildcard; the API confirms every run it
//    names belongs to that tenant.
//  - Short-lived (default 2 minutes, capped at 5) and minted per request, so a leaked token is nearly worthless.
// With the secrets seam the private key is a PEM key set (primary and secondary, VS-15): the active one signs and its id is the token's "kid";
// a refreshed set the provider refuses (VS-08) leaves the last good key in use.
// The token and the private key are never logged.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

/// <summary>Settings for the Runner's service token (configuration section <c>ServiceAuth</c>).</summary>
public sealed class ServiceAuthOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "ServiceAuth";

    /// <summary>Gets or sets the token issuer; must equal the Platform API's ServiceAuth:Issuer.</summary>
    public string Issuer { get; set; } = "agentplatform-agent-runner";

    /// <summary>Gets or sets the token audience; must equal the Platform API's ServiceAuth:Audience.</summary>
    public string Audience { get; set; } = "agentplatform-platform-api-internal";

    /// <summary>
    /// Gets or sets the audience of the token the Runner presents to the Credential Broker (build-connector-credentials); must equal the Broker's
    /// ServiceAuth:Audience and differ from <see cref="Audience"/>, so a token minted for one service is worthless at the other. Same issuer, key,
    /// client id and claims otherwise: the Broker validates the same token family.
    /// </summary>
    public string BrokerAudience { get; set; } = "agentplatform-credential-broker";

    /// <summary>Gets or sets the registered service client id (a row of tenancy.ServiceAccounts).</summary>
    public string ClientId { get; set; } = "agent-runner";

    /// <summary>Gets or sets the RSA private key as PEM text (PKCS#8 or PKCS#1). Held by the Runner only. Wins over <see cref="PrivateKeyPath"/>.</summary>
    public string PrivateKeyPem { get; set; } = string.Empty;

    /// <summary>Gets or sets the path of a PEM file holding the RSA private key (for a mounted secret).</summary>
    public string PrivateKeyPath { get; set; } = string.Empty;

    /// <summary>Gets or sets how long a minted token is valid. Must be positive; values above <see cref="ServiceTokenIssuer.MaxLifetime"/> (5 minutes) are clamped to it.</summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Mints tenant-scoped, RS256-signed service tokens.</summary>
public sealed class ServiceTokenIssuer
{
    /// <summary>The claim marking a service token (matches the Platform API's service scheme).</summary>
    public const string TokenUseClaim = "token_use";

    /// <summary>The value of <see cref="TokenUseClaim"/>.</summary>
    public const string ServiceTokenUse = "service";

    /// <summary>The service token's client id claim.</summary>
    public const string ClientIdClaim = "client_id";

    /// <summary>
    /// The signed claim carrying the machine name of the Runner that minted the token. It is OPTIONAL on validation and never trusted: the Broker and the Platform
    /// API record it as "reported host" in the audit trail (the signer asserted it; nothing verified it) and never base a decision on it.
    /// </summary>
    public const string HostClaim = "host";

    /// <summary>The longest a service token may live, whatever <see cref="ServiceAuthOptions.Lifetime"/> says.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(5);

    private readonly ServiceAuthOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly object _keyLock = new();
    private readonly IPlatformSecretProvider? _secrets;
    private RsaSecurityKey? _key;
    private string? _keyVersion;

    /// <summary>Creates the issuer.</summary>
    /// <param name="options">Service-auth settings.</param>
    /// <param name="timeProvider">Clock, injectable for tests.</param>
    /// <param name="secrets">The secrets provider; present only when the secrets seam is active, in which case the private key comes from it.</param>
    public ServiceTokenIssuer(IOptions<ServiceAuthOptions> options, TimeProvider timeProvider, IPlatformSecretProvider? secrets = null)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
        _secrets = secrets;

        // The provider must not accept a private key set this issuer cannot sign with (it keeps the last good set and flags the refusal instead).
        _secrets?.RegisterKeySetValidator(SecretNames.RunnerPrivateKey, set => set is SecretPemKeySet pem && pem.ToPemMap().Values.All(IsUsablePrivateKey));
    }

    /// <summary>Tells whether a PEM holds an RSA private key of at least 2048 bits that this issuer can sign with.</summary>
    /// <param name="pem">The PEM text (never logged).</param>
    /// <returns>True when usable.</returns>
    private static bool IsUsablePrivateKey(string pem)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            _ = rsa.ExportParameters(includePrivateParameters: true);
            return rsa.KeySize >= 2048;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Mints a service token for one tenant.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <returns>The compact JWT.</returns>
    /// <exception cref="ArgumentException">The tenant is empty.</exception>
    /// <exception cref="InvalidOperationException">No usable private key or client id is configured; the Runner refuses to sign with an implicit default.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an empty tenant, a blank client id or a non-positive lifetime.
    /// 2. Load (once) the RSA private key from PEM text or file; refuse a missing or too-small key.
    /// 3. Cap the lifetime at five minutes and sign RS256 with sub and client_id = the registered client id, the tenant, token_use and a unique jti.
    /// </remarks>
    public string Mint(Guid tenantId) => Mint(tenantId, _options.Audience);

    /// <summary>
    /// Mints a service token for one tenant with the CREDENTIAL BROKER's audience (<see cref="ServiceAuthOptions.BrokerAudience"/>): the same key, issuer, client id,
    /// tenant claim, token_use and short lifetime as <see cref="Mint(Guid)"/>, valid only at the Broker.
    /// </summary>
    /// <param name="tenantId">The run's tenant (the Broker also checks it equals the run's own tenant).</param>
    /// <returns>The compact JWT.</returns>
    /// <exception cref="ArgumentException">The tenant is empty.</exception>
    /// <exception cref="InvalidOperationException">No usable private key or client id is configured.</exception>
    public string MintForBroker(Guid tenantId) => Mint(tenantId, _options.BrokerAudience);

    /// <summary>Mints a service token for one tenant and one audience.</summary>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="audience">The audience (the Platform API's or the Broker's).</param>
    /// <returns>The compact JWT.</returns>
    private string Mint(Guid tenantId, string audience)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("A service token must be scoped to a real tenant.", nameof(tenantId));
        }

        if (string.IsNullOrWhiteSpace(_options.ClientId))
        {
            throw new InvalidOperationException("ServiceAuth:ClientId is not configured; the Runner cannot identify itself to the Platform API.");
        }

        var key = LoadKey();
        if (_options.Lifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("ServiceAuth:Lifetime must be positive; a service token that is already expired is a misconfiguration, not a default.");
        }

        // A leaked service token is only as dangerous as it is long-lived, so the lifetime is capped no matter what is configured.
        var lifetime = _options.Lifetime > MaxLifetime ? MaxLifetime : _options.Lifetime;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: audience,
            claims: new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, _options.ClientId),
                new Claim(ClientIdClaim, _options.ClientId),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim(TokenUseClaim, ServiceTokenUse),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new Claim(HostClaim, Environment.MachineName),
            },
            notBefore: now,
            expires: now.Add(lifetime),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.RsaSha256) { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } });

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private RsaSecurityKey LoadKey()
    {
        // With the secrets seam the key's version is checked on every mint (a cached lookup), so a rotated private key is used without a restart.
        // VS-15: the secret is a PEM key set (primary and secondary); the ACTIVE one signs. A plain PEM still works (the one-key set "legacy"). A refused
        // refresh (VS-08) returns the last accepted set, so the Runner keeps signing with the last good key.
        SecretPemKeySet? fromProvider;
        try
        {
            fromProvider = _secrets?.GetPemKeySetAsync(SecretNames.RunnerPrivateKey).GetAwaiter().GetResult();
        }
        catch (SecretConfigurationException)
        {
            throw new InvalidOperationException("ServiceAuth private key is not a valid RSA private key PEM (or key set).");
        }

        if (_key is not null && (fromProvider is null || fromProvider.Version == _keyVersion))
        {
            return _key;
        }

        lock (_keyLock)
        {
            if (_key is not null && (fromProvider is null || fromProvider.Version == _keyVersion))
            {
                return _key;
            }

            var pem = fromProvider is null ? _options.PrivateKeyPem : fromProvider.GetPem(fromProvider.ActiveId);
            if (fromProvider is null && string.IsNullOrWhiteSpace(pem) && !string.IsNullOrWhiteSpace(_options.PrivateKeyPath) && File.Exists(_options.PrivateKeyPath))
            {
                pem = File.ReadAllText(_options.PrivateKeyPath);
            }

            if (string.IsNullOrWhiteSpace(pem))
            {
                throw new InvalidOperationException("ServiceAuth:PrivateKeyPem (or ServiceAuth:PrivateKeyPath) is not configured; the Runner cannot call the Platform API.");
            }

            var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(pem);

                // ImportFromPem also accepts a PUBLIC key; a signer needs the private half, so prove it is there.
                _ = rsa.ExportParameters(includePrivateParameters: true);
            }
            catch (Exception ex) when (ex is CryptographicException or ArgumentException)
            {
                rsa.Dispose();
                if (_key is not null)
                {
                    // A new active key that cannot be imported never replaces a working one: keep signing with the last good key.
                    _keyVersion = fromProvider?.Version;
                    return _key;
                }

                throw new InvalidOperationException("ServiceAuth private key is not a valid RSA private key PEM.", ex);
            }

            if (rsa.KeySize < 2048)
            {
                rsa.Dispose();
                if (_key is not null)
                {
                    _keyVersion = fromProvider?.Version;
                    return _key;
                }

                throw new InvalidOperationException("The service RSA private key must be at least 2048 bits.");
            }

            _key = new RsaSecurityKey(rsa) { KeyId = fromProvider?.ActiveId };
            _keyVersion = fromProvider?.Version;
            return _key;
        }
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

/// <summary>Adds the tenant-scoped service token to every outbound Platform API request.</summary>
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
            ?? throw new InvalidOperationException("A Platform API call was made outside a ServiceCallScope; no tenant to scope the service token to.");

        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _issuer.Mint(tenantId));
        return base.SendAsync(request, cancellationToken);
    }
}
