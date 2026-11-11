// File: TenantMemberships.cs
// Result shapes for the tenant-switcher chunk: a caller's own tenant memberships (for the header
// menu and the dev switch check) and the dev-only sign-in directory entries (for the by-name
// sign-in page). Plain read models; no behaviour.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>One tenant a user belongs to, with the personas the user holds there.</summary>
/// <param name="TenantId">The tenant's id (tenancy.Tenants.TenantId).</param>
/// <param name="TenantName">The tenant's display name.</param>
/// <param name="Personas">Names of the personas held in that tenant (tenancy.TenantUserRoles), ordered; empty when none.</param>
public sealed record TenantMembership(Guid TenantId, string TenantName, IReadOnlyList<string> Personas);

/// <summary>A tenant listed for a dev sign-in user (name for display, id for posting back).</summary>
/// <param name="TenantId">The tenant's id.</param>
/// <param name="TenantName">The tenant's display name.</param>
public sealed record DevSignInTenant(Guid TenantId, string TenantName);

/// <summary>A user listed on the dev sign-in page with the tenants that user belongs to.</summary>
/// <param name="UserId">The user's id (posted back by the client, never shown).</param>
/// <param name="DisplayName">The user's display name.</param>
/// <param name="Email">The user's email.</param>
/// <param name="Tenants">The tenants the user is a member of, ordered by name.</param>
public sealed record DevSignInUser(Guid UserId, string DisplayName, string Email, IReadOnlyList<DevSignInTenant> Tenants);
