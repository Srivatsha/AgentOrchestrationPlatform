// File: DevAuthContracts.cs
// Wire-level request/response shapes for the dev-only token issuer endpoint - see
// Auth/JwtOptions.cs and Auth/DevTokenIssuer.cs for the placeholder-pending-a-real-IdP context.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/dev-auth/token</c>.</summary>
/// <param name="UserId">The user identity to stamp into the token's <c>sub</c> claim.</param>
/// <param name="TenantId">The tenant identity to stamp into the token's <c>tenant_id</c> claim.</param>
/// <param name="Role">One of <see cref="Auth.PlatformRoles"/>, stamped into the token's <c>role</c> claim.</param>
public sealed record DevTokenHttpRequest(Guid UserId, Guid TenantId, string Role);

/// <summary>Response body for <c>POST /api/v1/dev-auth/token</c>.</summary>
/// <param name="AccessToken">The signed JWT.</param>
/// <param name="ExpiresAtUtc">When the token expires, UTC.</param>
public sealed record DevTokenHttpResponse(string AccessToken, DateTime ExpiresAtUtc);
