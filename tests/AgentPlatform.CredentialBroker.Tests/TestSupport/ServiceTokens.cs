// File: ServiceTokens.cs
// Test support for the Credential Broker's app-to-app authentication: a throw-away RSA key pair standing in for the Runner's, a way to point a host
// under test at its PUBLIC half, and a token minter that can produce a good Runner-style service token or any one of the bad tokens the Broker must
// refuse (user-style HMAC token, alg none, wrong audience, wrong issuer, expired, over-long, unknown kid, foreign key, not a service token).
// The key pair is generated per test run and never written anywhere.

namespace AgentPlatform.CredentialBroker.Tests.TestSupport;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Hosting;
using Microsoft.IdentityModel.Tokens;

/// <summary>Everything about one token a test wants to mint. Defaults produce a valid Runner service token.</summary>
/// <param name="TenantId">The tenant claim.</param>
public sealed record TokenSpec(Guid TenantId)
{
    /// <summary>The issuer claim.</summary>
    public string Issuer { get; init; } = "agentplatform-agent-runner";

    /// <summary>The audience claim (the Broker's own by default).</summary>
    public string Audience { get; init; } = "agentplatform-credential-broker";

    /// <summary>The client_id claim (and the subject unless <see cref="Subject"/> is set).</summary>
    public string ClientId { get; init; } = "agent-runner";

    /// <summary>The sub claim, or null to equal the client id.</summary>
    public string? Subject { get; init; }

    /// <summary>The token_use claim.</summary>
    public string TokenUse { get; init; } = "service";

    /// <summary>How long the token lives, from its not-before time.</summary>
    public TimeSpan Lifetime { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>When the token starts (default: now). A time in the past makes an expired token.</summary>
    public DateTime? NotBefore { get; init; }

    /// <summary>The signing algorithm: RS256 (default), HS256 (a user-style symmetric token) or none.</summary>
    public string Algorithm { get; init; } = "RS256";

    /// <summary>The kid header, or null for none.</summary>
    public string? KeyId { get; init; }

    /// <summary>When true the token is signed with a freshly generated RSA key the Broker does not trust.</summary>
    public bool ForeignKey { get; init; }

    /// <summary>The signed host claim (the signer's asserted machine name); null omits the claim.</summary>
    public string? Host { get; init; }
}

/// <summary>A stand-in for the Runner's key pair, with helpers to configure a Broker host and mint tokens.</summary>
public static class ServiceTokens
{
    private static readonly RSA Runner = RSA.Create(2048);

    /// <summary>Gets the PUBLIC key PEM the Broker is configured with.</summary>
    public static string PublicPem { get; } = Runner.ExportSubjectPublicKeyInfoPem();

    /// <summary>Points a host under test at the test database and at the Runner stand-in's public key.</summary>
    /// <param name="builder">The web host builder of a <c>WebApplicationFactory</c>.</param>
    public static void Configure(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString());
        builder.UseSetting("ServiceAuth:PublicKeyPem", PublicPem);
        // build-project-connections R3-B3: the presence worker claims rows from ONE shared queue table, so a test host that polls would answer another test's check rows. Every test host turns the poll off;
        // the tests that exercise the worker drive it by hand (CredentialPresenceServiceTests).
        builder.UseSetting("CredentialBrokerPolicy:PresencePollInterval", "00:00:00");
    }

    /// <summary>Mints a token as described.</summary>
    /// <param name="spec">The token description.</param>
    /// <returns>The compact JWT (or an unsigned three-part token for alg none).</returns>
    public static string Mint(TokenSpec spec)
    {
        var start = spec.NotBefore ?? DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("sub", spec.Subject ?? spec.ClientId),
            new("client_id", spec.ClientId),
            new("tenant_id", spec.TenantId.ToString()),
            new("token_use", spec.TokenUse),
            new("jti", Guid.NewGuid().ToString()),
        };
        if (spec.Host is not null)
        {
            claims.Add(new Claim("host", spec.Host));
        }

        if (spec.Algorithm == "none")
        {
            var header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
            var payload = Base64UrlEncoder.Encode(System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["iss"] = spec.Issuer,
                ["aud"] = spec.Audience,
                ["sub"] = spec.Subject ?? spec.ClientId,
                ["client_id"] = spec.ClientId,
                ["tenant_id"] = spec.TenantId.ToString(),
                ["token_use"] = spec.TokenUse,
                ["nbf"] = new DateTimeOffset(start).ToUnixTimeSeconds(),
                ["exp"] = new DateTimeOffset(start + spec.Lifetime).ToUnixTimeSeconds(),
            }));
            return header + "." + payload + ".";
        }

        SigningCredentials credentials;
        if (spec.Algorithm == "HS256")
        {
            credentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes("a-user-token-signing-key-0123456789abcdef")), SecurityAlgorithms.HmacSha256);
        }
        else
        {
            var rsa = spec.ForeignKey ? RSA.Create(2048) : Runner;
            credentials = new SigningCredentials(new RsaSecurityKey(rsa) { KeyId = spec.KeyId }, SecurityAlgorithms.RsaSha256)
            {
                CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false },
            };
        }

        var token = new JwtSecurityToken(spec.Issuer, spec.Audience, claims, start, start + spec.Lifetime, credentials);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
