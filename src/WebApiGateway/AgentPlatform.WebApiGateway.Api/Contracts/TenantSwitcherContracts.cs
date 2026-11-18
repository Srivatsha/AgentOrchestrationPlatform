// File: TenantSwitcherContracts.cs
// Wire-level shapes for the tenant switcher: GET /api/v1/session/tenants (the caller's own
// memberships) and the dev-only POST /api/v1/dev-auth/switch-tenant and GET /api/v1/dev-auth/users.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>One tenant in <see cref="SessionTenantsHttpResponse"/>.</summary>
/// <param name="TenantId">The tenant's id.</param>
/// <param name="TenantName">The tenant's display name.</param>
/// <param name="Personas">Persona names the caller holds in that tenant.</param>
/// <param name="IsCurrent">Whether this is the tenant the presented token is for.</param>
public sealed record SessionTenantHttpItem(Guid TenantId, string TenantName, IReadOnlyList<string> Personas, bool IsCurrent);

/// <summary>Response body for <c>GET /api/v1/session/tenants</c>.</summary>
/// <param name="Tenants">The caller's own memberships, ordered by tenant name.</param>
public sealed record SessionTenantsHttpResponse(IReadOnlyList<SessionTenantHttpItem> Tenants);

/// <summary>Request body for <c>POST /api/v1/dev-auth/switch-tenant</c>.</summary>
/// <param name="TenantId">The tenant to switch to.</param>
public sealed record DevSwitchTenantHttpRequest(Guid TenantId);

/// <summary>A tenant under a user in <see cref="DevUsersHttpResponse"/>.</summary>
/// <param name="TenantId">The tenant id (posted back, never displayed).</param>
/// <param name="TenantName">The tenant name.</param>
public sealed record DevUserTenantHttpItem(Guid TenantId, string TenantName);

/// <summary>A user in <see cref="DevUsersHttpResponse"/>.</summary>
/// <param name="UserId">The user id (posted back, never displayed).</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Email">The email.</param>
/// <param name="Tenants">The tenants the user belongs to.</param>
public sealed record DevUserHttpItem(Guid UserId, string DisplayName, string Email, IReadOnlyList<DevUserTenantHttpItem> Tenants);

/// <summary>Response body for <c>GET /api/v1/dev-auth/users</c>.</summary>
/// <param name="Users">Every user with at least one tenant, ordered by display name.</param>
public sealed record DevUsersHttpResponse(IReadOnlyList<DevUserHttpItem> Users);
