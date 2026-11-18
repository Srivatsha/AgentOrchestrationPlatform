// File: DevTokenIssuer.cs
// The concrete signer behind DevAuthController - see JwtOptions.cs's file header for the full
// placeholder-pending-a-real-IdP account this class is part of. Issues a real, correctly signed
// HS256 JWT carrying the "sub" (user id) and "tenant_id" claims AgentPlatform.MultiTenancy's own
// ClaimBasedTenantResolutionStrategy reads. It carries identity only: authorization
// comes from database personas via IPermissionChecker, never from a token claim.

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using AgentPlatform.PlatformApi.Security.Authentication;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Issues dev-only signed JWTs for local testing - see this file's own and JwtOptions.cs's headers.</summary>
public sealed class DevTokenIssuer
{
    /// <summary>The bound signing key, issuer, audience, and token lifetime this issuer signs under.</summary>
    private readonly JwtOptions _options;

    /// <summary>Creates the issuer over the bound <see cref="JwtOptions"/>.</summary>
    /// <param name="options">The signing key, issuer, audience, and token lifetime to issue under.</param>
    /// <param name="keys">The live user signing key set (VS-15): when present, tokens are signed with its active key and carry its id as "kid".</param>
    public DevTokenIssuer(IOptions<JwtOptions> options, UserSigningKeys? keys = null)
    {
        _options = options.Value;
        _keys = keys;
    }

    /// <summary>The live key set; null when the issuer is built without one (it then signs with the configured key).</summary>
    private readonly UserSigningKeys? _keys;

    /// <summary>
    /// Issues a signed JWT for the given identity.
    /// </summary>
    /// <param name="userId">Becomes the token's <c>sub</c> claim.</param>
    /// <param name="tenantId">Becomes the token's <c>tenant_id</c> claim - the exact claim type
    /// <c>AgentPlatform.MultiTenancy.Infrastructure.Resolution.ClaimBasedTenantResolutionStrategy.TenantIdClaimType</c>
    /// reads, so a token issued here resolves correctly through the real, unmodified Multi-Tenancy
    /// library.</param>
    /// <returns>The encoded JWT string and its expiry, UTC.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <see cref="JwtOptions.SigningKeyBase64"/>
    /// is not configured - this component refuses to sign tokens with an implicit default key.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Decode the configured symmetric signing key; fail loudly if it is missing rather than
    ///    falling back to a hardcoded default (OWASP A02: no implicit, guessable key material).
    /// 2. Build the claim set: sub, tenant_id (identity only; no role claim).
    /// 3. Sign an HS256 JWT with the configured Issuer/Audience and a short, configured lifetime
    ///    (component-technical-specification.md §3's Security checklist: "short-lived access tokens").
    /// </remarks>
    public (string Token, DateTime ExpiresAtUtc) IssueToken(Guid userId, Guid tenantId)
    {
        if (string.IsNullOrWhiteSpace(_options.SigningKeyBase64))
        {
            throw new InvalidOperationException(
                "Jwt:SigningKeyBase64 is not configured. This dev token issuer refuses to sign with an implicit default key.");
        }

        SecurityKey signingKey = _keys is not null
            ? _keys.ActiveKey
            : new SymmetricSecurityKey(Convert.FromBase64String(_options.SigningKeyBase64));
        var signingCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim("tenant_id", tenantId.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var expiresAtUtc = DateTime.UtcNow.Add(_options.AccessTokenLifetime);
        var token = new JwtSecurityToken(
            issuer: _options.Issuer,
            audience: _options.Audience,
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: expiresAtUtc,
            signingCredentials: signingCredentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAtUtc);
    }
}
