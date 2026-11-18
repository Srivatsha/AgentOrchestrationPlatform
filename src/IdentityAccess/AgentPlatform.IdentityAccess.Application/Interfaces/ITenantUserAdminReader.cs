// File: ITenantUserAdminReader.cs
// Persistence port for the Admin user administration reads. Every method takes the tenant explicitly and
// reads only that tenant's members (tenancy.TenantUsers), so a user of another tenant can never appear.
// No authorization happens here; ITenantUserAdminService gates every call with personas.manage.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Reads the tenant's users and persona holders for the Admin screens.</summary>
public interface ITenantUserAdminReader
{
    /// <summary>Lists the tenant's users with the personas each holds.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="search">Optional text matched (contains, case-insensitive) against display name and email; null or blank lists everyone.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="page">The 1-based page (already normalised by the caller).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>One page of users ordered by display name then id, with the total matching the same search.</returns>
    Task<PagedResult<TenantUserAdminView>> ListUsersAsync(Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken = default);

    /// <summary>Lists every persona with the tenant users who hold it.</summary>
    /// <param name="tenantId">The tenant from the validated token.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>One entry per persona (including ones nobody holds), ordered by persona name.</returns>
    Task<IReadOnlyList<PersonaHolders>> ListPersonaHoldersAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
