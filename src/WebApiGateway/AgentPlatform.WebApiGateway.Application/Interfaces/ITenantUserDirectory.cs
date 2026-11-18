// File: ITenantUserDirectory.cs
// Resolves user ids to display names WITHIN the caller's tenant only (tenancy.TenantUsers join
// tenancy.Users). Exposes id + display name and nothing else - no email - so a member list does not leak
// contact data. A user from another tenant never appears.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>A tenant member as visible to colleagues.</summary>
/// <param name="UserId">The user id.</param>
/// <param name="DisplayName">Display name.</param>
public sealed record TenantMemberDto(Guid UserId, string DisplayName);

/// <summary>Tenant-scoped user lookup.</summary>
public interface ITenantUserDirectory
{
    /// <summary>All members of the tenant (capped at 1000), by name.</summary>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="ct">Propagates cancellation.</param>
    Task<IReadOnlyList<TenantMemberDto>> ListMembersAsync(Guid tenantId, CancellationToken ct);
}
