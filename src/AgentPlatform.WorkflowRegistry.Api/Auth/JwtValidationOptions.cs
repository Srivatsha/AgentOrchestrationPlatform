// File: JwtValidationOptions.cs
// Added 2026-10-30 (flat project scoping). A real, pre-existing bug this fixes: this host never
// registered JWT bearer authentication at all - Program.cs called UseTenantResolution() without
// UseAuthentication() ever running first, so HttpContext.User was always an empty, unauthenticated
// ClaimsPrincipal regardless of a request's Authorization header, which means
// AgentPlatform.MultiTenancy's ClaimBasedTenantResolutionStrategy (reads tenant_id off
// HttpContext.User) could never resolve a tenant for ANY real browser request - every one was
// rejected with 401 tenant_not_resolved. Verified directly: a real dev token, minted by the
// Gateway's own DevTokenIssuer and already proven valid there, was rejected here with exactly that
// error until this fix. This was never caught earlier because no prior verification pass actually
// drove Studio's "Publish" button (or now, a Project's "New workflow" action) through a real
// browser against this host - only the Gateway-routed workflow-studio chat endpoint was ever
// Playwright-tested end to end.
//
// This host only VALIDATES tokens (it never issues one - AgentPlatform.WebApiGateway.Api/Auth/
// DevTokenIssuer.cs is the one issuer in this system, by design), so this type is deliberately
// narrower than that component's own JwtOptions: no SigningKeyBase64 default, no
// AccessTokenLifetime. Issuer/Audience/SigningKeyBase64 values here MUST match the Gateway's own
// Jwt configuration exactly - they are the same symmetric key validating the same tokens across
// two hosts, not two independent configurations that happen to agree today.

namespace AgentPlatform.WorkflowRegistry.Api.Auth;

/// <summary>Binds the <c>Jwt</c> configuration section this host validates incoming bearer tokens against.</summary>
public sealed class JwtValidationOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "Jwt";

    /// <summary>The <c>iss</c> claim value this host requires - must match the Gateway's own <c>Jwt:Issuer</c>.</summary>
    public string Issuer { get; set; } = "https://webapi-gateway.local.agentplatform";

    /// <summary>The <c>aud</c> claim value this host requires - must match the Gateway's own <c>Jwt:Audience</c>.</summary>
    public string Audience { get; set; } = "agentplatform-console";

    /// <summary>
    /// The symmetric HMAC-SHA256 signing key, base64-encoded - must be the exact same key value as
    /// the Gateway's own <c>Jwt:SigningKeyBase64</c> (see that component's Auth/JwtOptions.cs for
    /// why it is a dev-only placeholder, never a real secret, in this environment). No fallback
    /// default, so a missing value fails startup loudly rather than silently accepting unsigned
    /// tokens.
    /// </summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;
}
