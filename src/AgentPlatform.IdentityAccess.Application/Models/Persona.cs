// File: Persona.cs
// Read projection of one tenancy.Roles row joined with its full tenancy.RolePermissions/
// Permissions grant set - the "named, permission-bearing persona" component spec §18's
// Responsibility section describes. Immutable DTO, not a Domain aggregate: nothing here enforces an
// invariant beyond "these are the facts as read" (the real invariants - e.g. the Last-Admin guard -
// live in EfPersonaAssignmentStore/PersonaAssignmentService, not here), matching
// build-projects-service's ProjectMember.cs/ProjectSummary.cs precedent for why plain read DTOs
// live in Application.Models rather than Domain.Entities.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>One persona (a <c>tenancy.Roles</c> row) and the full set of permission codes it grants.</summary>
/// <param name="RoleId">The persona's <c>tenancy.Roles.RoleId</c>.</param>
/// <param name="Name">The persona's unique name, e.g. <c>"Admin"</c> or <c>"Project Owner"</c>.</param>
/// <param name="PermissionCodes">Every <c>tenancy.Permissions.Code</c> this persona grants, via
/// <c>tenancy.RolePermissions</c>.</param>
public sealed record Persona(Guid RoleId, string Name, IReadOnlyList<string> PermissionCodes);
