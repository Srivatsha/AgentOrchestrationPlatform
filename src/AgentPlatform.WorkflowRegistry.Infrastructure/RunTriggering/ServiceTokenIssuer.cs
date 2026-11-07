// File: ServiceTokenIssuer.cs
// Mints the short-lived bearer token a trigger uses to start a run through the Gateway's ordinary
// POST /api/v1/runs. A fired trigger has no human caller, but the Gateway derives the tenant ONLY
// from validated claims (never a request field), so the trigger has to present claims of its own.
// This reuses the platform's single bearer-token mechanism - same HS256 key, issuer and audience
// the Gateway already validates - rather than adding a second service-to-service auth scheme or an
// unauthenticated "from-trigger" endpoint that would need its own tenant-trust story.
//
// The tenant claim is NOT taken from the trigger row (it has none); it is looked up from the owning
// workflow by SqlWorkflowTenantLookup, so a trigger can only ever start a run in the tenant that
// owns its workflow. Implemented with HMACSHA256 + System.Text.Json (both in-box) on purpose:
// pulling Microsoft.IdentityModel into this library would drag the vulnerable System.Text.Json 6.x
// transitive graph that the Api projects have to pin around (see their csproj comments).

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>The <c>Jwt</c> settings used to mint trigger tokens - must equal the Gateway's own.</summary>
public sealed class ServiceTokenOptions
{
    /// <summary>The configuration section this binds from (the same one the Gateway and Registry Api use).</summary>
    public const string SectionName = "Jwt";

    /// <summary>The <c>iss</c> claim the Gateway requires.</summary>
    public string Issuer { get; set; } = "https://webapi-gateway.local.agentplatform";

    /// <summary>The <c>aud</c> claim the Gateway requires.</summary>
    public string Audience { get; set; } = "agentplatform-console";

    /// <summary>Base64 HMAC key. No default: a missing key fails the first fire loudly instead of signing with a guessable one.</summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;

    /// <summary>How long a minted token stays valid. One request needs seconds; keep it short.</summary>
    public TimeSpan TokenLifetime { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Signs HS256 JWTs for trigger-initiated runs.</summary>
public sealed class ServiceTokenIssuer
{
    private readonly ServiceTokenOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the issuer.</summary>
    /// <param name="options">Signing key, issuer, audience and lifetime.</param>
    /// <param name="timeProvider">Clock, injectable for tests.</param>
    public ServiceTokenIssuer(IOptions<ServiceTokenOptions> options, TimeProvider timeProvider)
    {
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    /// <summary>Issues an identity-only token acting as a trigger inside one tenant. The Gateway admits it for run start only, after confirming the subject is an enabled trigger of that tenant.</summary>
    /// <param name="triggerId">Becomes <c>sub</c>, so the Gateway's logs attribute the run to the trigger.</param>
    /// <param name="tenantId">Becomes <c>tenant_id</c>: the workflow's owning tenant.</param>
    /// <returns>The compact JWT.</returns>
    /// <exception cref="InvalidOperationException">No signing key is configured.</exception>
    public string Issue(Guid triggerId, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(_options.SigningKeyBase64))
        {
            throw new InvalidOperationException(
                "Jwt:SigningKeyBase64 is not configured for the trigger run starter; it must equal the Gateway's value.");
        }

        var now = _timeProvider.GetUtcNow();
        var header = new Dictionary<string, object> { ["alg"] = "HS256", ["typ"] = "JWT" };
        var payload = new Dictionary<string, object>
        {
            ["sub"] = triggerId.ToString(),
            ["tenant_id"] = tenantId.ToString(),
            ["jti"] = Guid.NewGuid().ToString(),
            ["iss"] = _options.Issuer,
            ["aud"] = _options.Audience,
            ["nbf"] = now.ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.Add(_options.TokenLifetime).ToUnixTimeSeconds(),
        };

        var signingInput = Base64Url(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        using var hmac = new HMACSHA256(Convert.FromBase64String(_options.SigningKeyBase64));
        return signingInput + "." + Base64Url(hmac.ComputeHash(Encoding.ASCII.GetBytes(signingInput)));
    }

    /// <summary>Encodes bytes as base64url, the alphabet a JWT requires.</summary>
    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
