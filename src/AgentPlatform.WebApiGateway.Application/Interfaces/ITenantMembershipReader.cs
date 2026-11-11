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

    /// <summary>DEV ONLY: lists every user that belongs to at least one tenant, with tenants by name.</summary>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>Users ordered by display name.</returns>
    Task<IReadOnlyList<DevSignInUser>> ListDevSignInUsersAsync(CancellationToken ct);
}
