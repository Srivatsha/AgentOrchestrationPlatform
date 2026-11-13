// File: ITenantUserAdminService.cs
// The Admin-only user administration reads (build-admin-users; a spec section 18 addition). Both methods require
// personas.manage for the ambient caller in the given tenant and throw PersonaAuthorizationException otherwise,
// so the guard holds even when a host forgets to gate the route (the same defense in depth as
// IPersonaAssignmentService). The tenant is always the validated token's.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Admin-only listing of tenant users and persona holders.</summary>
public interface ITenantUserAdminService
{
    /// <summary>Lists the tenant's users with their personas and email.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="search">Optional name/email text filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The users.</returns>
    /// <exception cref="Domain.Exceptions.PersonaAuthorizationException">The caller does not hold personas.manage.</exception>
    Task<IReadOnlyList<TenantUserAdminView>> ListUsersAsync(Guid tenantId, string? search, CancellationToken cancellationToken = default);

    /// <summary>Lists each persona with the people who hold it.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The personas with holders.</returns>
    /// <exception cref="Domain.Exceptions.PersonaAuthorizationException">The caller does not hold personas.manage.</exception>
    Task<IReadOnlyList<PersonaHolders>> ListPersonaHoldersAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
