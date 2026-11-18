// File: TenantUserAdminModels.cs
// Read models for the Admin-only user administration screens (build-admin-users): the tenant's user list with
// the personas each user holds, and the holders of each persona. Email appears ONLY in these models, which are
// reachable only through ITenantUserAdminService (personas.manage); the name-only Studio directory is unchanged.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>A persona held by a user (an existing tenancy.Roles row).</summary>
/// <param name="PersonaRoleId">The persona's role id.</param>
/// <param name="Name">The persona's name.</param>
public sealed record PersonaRef(Guid PersonaRoleId, string Name);

/// <summary>One tenant user as the Admin Users page shows them.</summary>
/// <param name="UserId">The user id.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Email">The email address (Admin-only data).</param>
/// <param name="Personas">The personas the user holds in this tenant.</param>
/// <param name="Status">"Active" when the user holds at least one persona; "NoPersona" for a member with none (cannot do anything yet).</param>
public sealed record TenantUserAdminView(Guid UserId, string DisplayName, string Email, IReadOnlyList<PersonaRef> Personas, string Status);

/// <summary>A person who holds a persona (no email: names are enough to see who holds what).</summary>
/// <param name="UserId">The user id.</param>
/// <param name="DisplayName">The display name.</param>
public sealed record PersonaHolder(Guid UserId, string DisplayName);

/// <summary>A persona with the tenant users who currently hold it.</summary>
/// <param name="PersonaRoleId">The persona's role id.</param>
/// <param name="PersonaName">The persona's name.</param>
/// <param name="Holders">The tenant users holding it (empty when nobody does).</param>
public sealed record PersonaHolders(Guid PersonaRoleId, string PersonaName, IReadOnlyList<PersonaHolder> Holders);
