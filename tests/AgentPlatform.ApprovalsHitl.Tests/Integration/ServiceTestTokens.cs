// File: ServiceTestTokens.cs
// Test-time RSA service tokens for the Approvals API suites (build-platform-api-consolidation). The key pair is generated
// when the test run starts and never written to disk or committed; the host under test is given only the PUBLIC half, exactly
// as production gives the Platform API only the Runner's public key. A second, unrelated pair models "signed with a different key".

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;

using Microsoft.IdentityModel.Tokens;

/// <summary>Mints RS256 service tokens for tests.</summary>
public static class ServiceTestTokens
{
    /// <summary>The service issuer the host is configured with.</summary>
    public const string Issuer = "agentplatform-agent-runner";

    /// <summary>The service audience the host is configured with.</summary>
    public const string Audience = "agentplatform-platform-api-internal";

    private static readonly RSA RunnerKey = RSA.Create(2048);
    private static readonly RSA OtherKey = RSA.Create(2048);

    /// <summary>Gets the public key (PEM) of the legitimate service signer, the only key material the host receives.</summary>
    public static string PublicPem => RunnerKey.ExportSubjectPublicKeyInfoPem();

    /// <summary>Mints a token signed with the legitimate SERVICE key but claiming the given (for example USER) issuer, audience and subject.</summary>
    /// <param name="issuer">The issuer to claim.</param>
    /// <param name="audience">The audience to claim.</param>
    /// <param name="tenantId">The tenant claim.</param>
    /// <param name="subject">The subject claim.</param>
    /// <returns>The compact JWT.</returns>
    public static string MintClaiming(string issuer, string audience, Guid tenantId, string subject)
    {
        var token = new JwtSecurityToken(
            issuer,
            audience,
            new[] { new Claim("sub", subject), new Claim("tenant_id", tenantId.ToString()) },
            DateTime.UtcNow,
            DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(RunnerKey), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>Mints a service token.</summary>
    /// <param name="tenantId">The single acting tenant.</param>
    /// <param name="clientId">The registered service client id.</param>
    /// <param name="signWithOtherKey">Sign with the unrelated key instead of the legitimate one.</param>
    /// <returns>The compact JWT.</returns>
    public static string Mint(Guid tenantId, string clientId = "agent-runner", bool signWithOtherKey = false)
    {
        var token = new JwtSecurityToken(
            Issuer,
            Audience,
            new[]
            {
                new Claim("sub", clientId),
                new Claim("client_id", clientId),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("token_use", "service"),
            },
            DateTime.UtcNow,
            DateTime.UtcNow.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(signWithOtherKey ? OtherKey : RunnerKey), SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
