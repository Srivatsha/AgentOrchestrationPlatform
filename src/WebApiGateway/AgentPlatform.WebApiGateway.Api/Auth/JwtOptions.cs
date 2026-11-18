// File: JwtOptions.cs
// Configuration for THIS COMPONENT'S OWN dev-only local JWT bearer token issuer and validator.
//
// ============================================================================================
// PLACEHOLDER FOR AN UNMADE PLATFORM DECISION - READ BEFORE CHANGING ANYTHING HERE.
// ============================================================================================
// component-technical-specification.md §3 names the open decision explicitly: "identity provider
// (Entra ID / Okta / Keycloak)" - this chunk's own SKILL.md repeats it as a decision this chunk
// "must make explicit, not default silently." No real Entra ID/Okta/Keycloak tenant is configured
// anywhere in this environment (per this chunk's own dispatch brief), so this component builds
// REAL, CORRECT ASP.NET Core JWT bearer authentication middleware and REAL, CORRECT claims-based
// policy authorization (wired through AgentPlatform.MultiTenancy's own claim-based resolution
// strategy, ClaimBasedTenantResolutionStrategy reading the "tenant_id" claim - never
// reimplemented) - against a REAL local token issuer this component itself signs and validates,
// standing in for whichever external IdP eventually gets chosen.
//
// This is a genuine, working authentication system for THIS environment - tokens are real signed
// JWTs, signature validation is real, expiry is enforced, claims are real - but it is explicitly,
// permanently NOT a finished IdP integration:
//   - SigningKey below is a per-environment symmetric HMAC key (HS256), not an external IdP's
//     asymmetric signing key (RS256/JWKS) - swapping in a real IdP means replacing symmetric-key
//     validation with OIDC discovery-document-based asymmetric validation
//     (AddJwtBearer(options => options.Authority = "https://<tenant>.okta.com/...")), a
//     configuration change at the composition root (Program.cs) only - no controller or policy
//     code depends on how the key material was produced.
//   - Controllers/DevAuthController.cs issues a token for ANY caller-supplied identity with NO
//     real credential check (no password, no MFA, no external directory lookup) - this is
//     explicitly a developer/test convenience, gated to Development or an explicit opt-in flag
//     (see DevAuthController.cs's own file header), never a substitute for a real login flow.
// Whoever picks the real IdP replaces AddJwtBearer's options (Authority/signing key source) and
// deletes DevAuthController - every [Authorize(Policy = "...")] attribute, every claims-based
// policy requirement, and AgentPlatform.MultiTenancy's own tenant_id claim reading are already
// correct and need no change.
// ============================================================================================

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Binds the <c>Jwt</c> configuration section for this component's dev-only token issuer/validator.</summary>
public sealed class JwtOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "Jwt";

    /// <summary>The <c>iss</c> claim value this issuer stamps, and the validator requires.</summary>
    public string Issuer { get; set; } = "https://webapi-gateway.local.agentplatform";

    /// <summary>The <c>aud</c> claim value this issuer stamps, and the validator requires.</summary>
    public string Audience { get; set; } = "agentplatform-console";

    /// <summary>
    /// The symmetric HMAC-SHA256 signing key, base64-encoded. MUST be overridden via
    /// configuration/environment variable outside local development - the value in
    /// <c>appsettings.Development.json</c> is a fixed, publicly-visible placeholder, never a
    /// real secret, and this class intentionally has no fallback default so a missing production
    /// value fails startup loudly rather than silently signing tokens with a known key.
    /// </summary>
    public string SigningKeyBase64 { get; set; } = string.Empty;

    /// <summary>How long an issued access token is valid for - short-lived per this component's
    /// own Security checklist ("short-lived access tokens").</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromMinutes(15);
}
