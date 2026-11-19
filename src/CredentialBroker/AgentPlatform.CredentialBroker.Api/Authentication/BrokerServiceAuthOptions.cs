// File: BrokerServiceAuthOptions.cs
// Settings and constants of the Credential Broker's app-to-app authentication (configuration section ServiceAuth, the same section name the Platform
// API uses, with the Broker's OWN audience). Public key material only: the Broker can validate a Runner service token but can never mint one.

namespace AgentPlatform.CredentialBroker.Api.Authentication;

/// <summary>Names of the Broker's one authentication scheme.</summary>
public static class BrokerAuthSchemes
{
    /// <summary>Validates the Runner's asymmetric (RS256/ES256) service token.</summary>
    public const string Service = "BrokerServiceBearer";
}

/// <summary>The policies the two routes require; each demands one <c>svc.*</c> permission held by an active service account.</summary>
public static class BrokerPolicies
{
    /// <summary>POST /credentials requires <see cref="BrokerPermissions.Lease"/>.</summary>
    public const string Lease = "BrokerLease";

    /// <summary>POST /credentials/revoke requires <see cref="BrokerPermissions.Revoke"/>.</summary>
    public const string Revoke = "BrokerRevoke";

    /// <summary>POST /credentials/probe requires <see cref="BrokerPermissions.Probe"/>.</summary>
    public const string Probe = "BrokerProbe";
}

/// <summary>The service permission codes (rows of tenancy.ServicePermissions, seeded by migration 0049).</summary>
public static class BrokerPermissions
{
    /// <summary>Lease a credential.</summary>
    public const string Lease = "svc.credentials.lease";

    /// <summary>Revoke a lease the caller was issued.</summary>
    public const string Revoke = "svc.credentials.revoke";

    /// <summary>Lease the run-less probe credential of one claimed connection test (the Runner's test-connection worker).</summary>
    public const string Probe = "svc.credentials.probe";
}

/// <summary>The token claim names the Broker reads (claims stay as issued; inbound claim mapping is off).</summary>
public static class BrokerClaims
{
    /// <summary>The registered service client id.</summary>
    public const string ClientId = "client_id";

    /// <summary>The single tenant the token is scoped to.</summary>
    public const string TenantId = "tenant_id";

    /// <summary>Marks a service token.</summary>
    public const string TokenUse = "token_use";

    /// <summary>The value of <see cref="TokenUse"/> for a service token.</summary>
    public const string ServiceTokenUse = "service";

    /// <summary>The subject; must equal the client id.</summary>
    public const string Subject = "sub";
}

/// <summary>Service token validation settings (configuration section <c>ServiceAuth</c>).</summary>
public sealed class BrokerServiceAuthOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "ServiceAuth";

    /// <summary>The audience the Platform API uses for the same Runner; the Broker refuses to be configured with it, so a token minted for the Platform API is never valid here.</summary>
    public const string DefaultPlatformApiAudience = "agentplatform-platform-api-internal";

    /// <summary>Gets or sets the audience the DEPLOYED Platform API uses (ServiceAuth:PlatformApiAudience); the Broker refuses to be configured with it (and with the default constant). Defaults to <see cref="DefaultPlatformApiAudience"/>.</summary>
    public string PlatformApiAudience { get; set; } = DefaultPlatformApiAudience;

    /// <summary>Gets or sets the expected issuer; must equal the Runner's ServiceAuth:Issuer.</summary>
    public string Issuer { get; set; } = "agentplatform-agent-runner";

    /// <summary>Gets or sets the expected audience: the Broker's own, distinct from the Platform API's.</summary>
    public string Audience { get; set; } = "agentplatform-credential-broker";

    /// <summary>Gets or sets the public key as PEM text (SubjectPublicKeyInfo) or the PEM key-set JSON. Wins over <see cref="PublicKeyPath"/> when both are set.</summary>
    public string PublicKeyPem { get; set; } = string.Empty;

    /// <summary>Gets or sets the path of a PEM file holding the public key.</summary>
    public string PublicKeyPath { get; set; } = string.Empty;

    /// <summary>Gets or sets the longest a token may live (not-before to expiry), in seconds. Defaults to 300 (the Runner caps its tokens at five minutes).</summary>
    public int MaxTokenLifetimeSeconds { get; set; } = 300;

    /// <summary>Gets or sets how many FAILED authentications one source group (IPv4 address or IPv6 /64) may make per window before it is answered 429 (CC-F04). 0 disables the limit. Default 60.</summary>
    public int FailureRateLimitPermits { get; set; } = 60;

    /// <summary>Gets or sets the length of that window in seconds. Default 60.</summary>
    public int FailureRateLimitWindowSeconds { get; set; } = 60;

    /// <summary>Gets or sets how often the public key set is re-read from the Broker's secret store, in seconds. Defaults to 60. Zero or less disables the refresh after start.</summary>
    public int KeyRefreshSeconds { get; set; } = 60;
}
