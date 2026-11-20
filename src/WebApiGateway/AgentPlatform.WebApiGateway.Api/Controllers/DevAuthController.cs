// File: DevAuthController.cs
// The dev-only token-issuing endpoint - see Auth/JwtOptions.cs's file header for the full
// placeholder-pending-a-real-IdP account. Deliberately performs NO real credential check: it
// issues a token for whatever (userId, tenantId) the caller asks for. This is safe ONLY
// because it is gated shut outside Development unless an operator explicitly opts in
// (Auth:EnableDevTokenIssuer=true) - see IsEnabled()'s own doc comment - and because it must be
// deleted, not merely left disabled, once a real IdP is wired in (JwtOptions.cs's header spells
// out exactly what changes then).

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Issues dev-only signed JWTs - see this file's own header before using this in any shared environment.</summary>
/// <remarks>
/// Excluded from ApiExplorer (and therefore the published OpenAPI/Swagger document) via
/// <see cref="ApiExplorerSettingsAttribute"/> below, per security-agent review of this chunk: a
/// route that mints a token for any caller-supplied identity should not be advertised in the API
/// surface even when Swagger happens to be enabled - the real Console/Studio contract never needs
/// to reference it.
/// </remarks>
[ApiController]
[Route("api/v1/dev-auth")]
[AllowAnonymous]
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class DevAuthController : ControllerBase
{
    /// <summary>Signs the requested token.</summary>
    private readonly DevTokenIssuer _issuer;
    /// <summary>Used to default-enable this endpoint only in Development.</summary>
    private readonly IWebHostEnvironment _environment;
    /// <summary>Used to read the explicit <c>Auth:EnableDevTokenIssuer</c> opt-in outside Development.</summary>
    private readonly IConfiguration _configuration;

    /// <summary>Creates the controller over the token issuer and the flags that gate it.</summary>
    /// <param name="issuer">Signs the requested token.</param>
    /// <param name="environment">Used to default-enable this endpoint only in Development.</param>
    /// <param name="configuration">Used to read the explicit <c>Auth:EnableDevTokenIssuer</c> opt-in outside Development.</param>
    public DevAuthController(DevTokenIssuer issuer, IWebHostEnvironment environment, IConfiguration configuration)
    {
        _issuer = issuer;
        _environment = environment;
        _configuration = configuration;
    }

    /// <summary>
    /// Issues a signed JWT for the requested identity, with no real credential check.
    /// </summary>
    /// <param name="request">The identity to stamp into the token.</param>
    /// <returns>200 with the token, or 404 if this endpoint is disabled in this environment.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse to serve this endpoint at all (404, indistinguishable from a route that does not
    ///    exist) unless running in Development or explicitly opted into via configuration - a
    ///    real production deployment must never expose an unauthenticated token mint. The disabled answer writes no audit row
    ///    (the request is marked handled; build-platform-audit PA-F01).
    /// 2. Reject an empty user or tenant id as a 400.
    /// 3. Issue an identity-only token via DevTokenIssuer. Any role the caller sends is ignored:
    ///    the user's authority comes from its database personas on every request.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.DevTokenIssued)]
    [HttpPost("token")]
    public IActionResult IssueToken([FromBody] DevTokenHttpRequest request)
    {
        if (!IsEnabled())
        {
            // build-platform-audit PA-F01: a disabled route writes NOTHING (an anonymous caller must not be able to append rows, even deferred ones).
            HttpContext.AuditFacts().Handled = true;
            return NotFound();
        }

        if (request.UserId == Guid.Empty || request.TenantId == Guid.Empty)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "UserId and TenantId must not be empty.");
        }

        var (token, expiresAtUtc) = _issuer.IssueToken(request.UserId, request.TenantId);
        return Ok(new DevTokenHttpResponse(token, expiresAtUtc));
    }

    /// <summary>Whether this dev-only endpoint should respond at all in the current environment.</summary>
    /// <returns><c>true</c> in Development, or outside Development only when
    /// <c>Auth:EnableDevTokenIssuer</c> is explicitly set to <c>true</c>.</returns>
    private bool IsEnabled() =>
        _environment.IsDevelopment() || _configuration.GetValue<bool>("Auth:EnableDevTokenIssuer");
}
