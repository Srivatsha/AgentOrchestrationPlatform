// File: PersonaCatalog.cs
// The concrete IPersonaCatalog.
//
// WHY `tenantId` IS ACCEPTED BUT NOT USED TO FILTER THE RESULT - A DELIBERATE, FLAGGED JUDGMENT
// CALL, NOT AN OVERSIGHT. component-technical-specification.md §18's fixed signature is
// `ListPersonasAsync(Guid tenantId)`, but data-model-specification.md §4.1's real DDL for
// tenancy.Roles/tenancy.Permissions/tenancy.RolePermissions carries no TenantId column on any of
// the three tables - only tenancy.TenantUserRoles (the ASSIGNMENT, not the catalog) is tenant-
// scoped. Adding a TenantId column to Roles/Permissions/RolePermissions purely to make this
// parameter meaningful would be exactly the kind of schema change data-engineer-agent.md's
// "Normalization discipline" section warns against inventing without first checking whether the
// chunk's own brief already explains the shape: here it does - component spec §18's Responsibility
// section describes a GLOBAL catalog of five personas, identically defined for every tenant, with
// only the ASSIGNMENT of a persona to a user being per-tenant (tenancy.TenantUserRoles' own doc
// comment: "A user's role is scoped per tenant: Admin in tenant A can be Viewer in tenant B" - the
// persona Admin itself, and what it grants, is the same bundle everywhere). This method therefore
// returns the identical five-persona catalog regardless of which tenantId is passed - flagged here,
// and in this chunk's completion report, for Architect confirmation that the signature's tenantId
// parameter is intentionally a forward-compatibility placeholder (e.g. for a future per-tenant
// persona customization feature) rather than a currently-meaningful filter.

namespace AgentPlatform.IdentityAccess.Application.Services;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>The concrete <see cref="IPersonaCatalog"/>.</summary>
public sealed class PersonaCatalog : IPersonaCatalog
{
    private readonly IPersonaDefinitionReader _reader;

    /// <summary>Creates the catalog.</summary>
    /// <param name="reader">Read-only port over the persona catalog.</param>
    public PersonaCatalog(IPersonaDefinitionReader reader)
    {
        _reader = reader;
    }

    /// <inheritdoc />
    /// <remarks>See this file's header for why <paramref name="tenantId"/> is accepted but does not
    /// filter the result.</remarks>
    public Task<IReadOnlyList<Persona>> ListPersonasAsync(Guid tenantId) =>
        _reader.ListAllPersonasAsync();
}
