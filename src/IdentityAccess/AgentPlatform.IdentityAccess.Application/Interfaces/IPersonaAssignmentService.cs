// File: IPersonaAssignmentService.cs
// The literal public contract from component-technical-specification.md §18's "Core contracts"
// block. Every mutating call here is the highest-blast-radius write in the platform's UI surface
// (§1's addendum) - see PersonaAssignmentService.cs's own header for the authorization and
// Last-Admin-guard discipline wrapped around AssignAsync/RevokeAsync.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Assign or revoke a persona for a user. Every mutating call here is the highest-blast-
/// radius write in the platform's UI surface - see §1's addendum.</summary>
public interface IPersonaAssignmentService
{
    /// <remarks>Writing TenantUserRoles directly — this is additive (a
    /// user may hold more than one persona at once); it is not a
    /// single-slot "set the role" operation.</remarks>
    Task AssignAsync(Guid tenantId, Guid userId, Guid personaRoleId);

    Task RevokeAsync(Guid tenantId, Guid userId, Guid personaRoleId);

    Task<IReadOnlyList<Persona>> ListAssignedAsync(Guid tenantId, Guid userId);
}
