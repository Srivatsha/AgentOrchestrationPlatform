// File: SessionContracts.cs
// Wire-level response shape for GET /api/v1/session/me - see SessionController.cs's own header
// for the real UX bug this fixes.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>Response body for <c>GET /api/v1/session/me</c>.</summary>
/// <param name="TenantName">The caller's own tenant's display name (<c>tenancy.Tenants.Name</c>), or <c>null</c> if it could not be resolved.</param>
/// <param name="UserDisplayName">The caller's own display name (<c>tenancy.Users.DisplayName</c>), or <c>null</c> if it could not be resolved.</param>
/// <param name="PermissionCodes">The permission codes the caller holds through database personas in this tenant. Console guards and nav read them as UX only.</param>
public sealed record SessionProfileHttpResponse(string? TenantName, string? UserDisplayName, IReadOnlyList<string> PermissionCodes);
