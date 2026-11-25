// File: ITenantMembershipReader.cs
// Read-only membership lookups for the tenant switcher. Every method takes the user id from the
// validated caller (never from client input) except the dev-only sign-in directory, which is only
// ever reachable through endpoints that are not registered outside Development.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Reads tenancy.TenantUsers / TenantUserRoles for the tenant switcher.</summary>
public interface ITenantMembershipReader
{
    /// <summary>Lists the tenants a user belongs to, with the user's personas in each.</summary>
    /// <param name="userId">The caller's own id, from the validated "sub" claim.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>Memberships ordered by tenant name; empty when the user belongs to none.</returns>
    Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(Guid userId, CancellationToken ct);

    /// <summary>Whether the user is a member of the tenant.</summary>
    /// <param name="userId">The caller's own id.</param>
    /// <param name="tenantId">The requested tenant (untrusted).</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns><c>true</c> only when a tenancy.TenantUsers row exists.</returns>
    Task<bool> IsMemberAsync(Guid userId, Guid tenantId, CancellationToken ct);

    /// <summary>
    /// DEV ONLY: lists the users for the dev sign-in page, with all their tenants by name: the members of a dev seed tenant
    /// (tenant id starting 11111111-1111-1111-1111-), plus, when <paramref name="search"/> is given, up to 50 users whose
    /// display name or email starts with it. Never the whole user table (a large database would time out).
    /// </summary>
    /// <param name="search">Optional name or email prefix (trimmed, capped at 64 characters); null or blank adds nothing.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>Users ordered by display name.</returns>
    Task<IReadOnlyList<DevSignInUser>> ListDevSignInUsersAsync(string? search, CancellationToken ct);
}
