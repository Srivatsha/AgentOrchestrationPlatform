// File: IAssigneeResolutionService.cs
// Resolves an AssigneeRule against the real tenancy.Users/tenancy.TenantUserRoles/tenancy.Roles
// schema (data-model-specification.md). Every method takes an explicit tenantId parameter rather
// than reading it from the ambient ITenantContextAccessor, deliberately: this service is called
// from two shapes of caller with different tenant context - a request-scoped path (CreateAsync/
// the authorization check, where the ambient tenant IS resolved) and the SLA monitor's
// system-level sweep (which has none, and instead already knows each breached task's own tenant
// via IApprovalTaskStore.GetOwningTenantIdAsync's cross-tenant lookup). An explicit parameter
// makes both call sites equally correct without this service needing to know which shape it's
// being called from.

namespace AgentPlatform.ApprovalsHitl.Application.Interfaces;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Resolves an <see cref="AssigneeRule"/> to concrete, contactable users.</summary>
public interface IAssigneeResolutionService
{
    /// <summary>
    /// Resolves every concrete user an assignee rule names, within a given tenant.
    /// </summary>
    /// <param name="rule">The rule to resolve.</param>
    /// <param name="tenantId">The tenant to resolve within - a role rule only ever matches role
    /// membership recorded for this tenant (<c>tenancy.TenantUserRoles</c> is itself per-tenant).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every matching user, with contact details for notification. Empty (never null) if none match.</returns>
    Task<IReadOnlyList<ResolvedAssignee>> ResolveAsync(AssigneeRule rule, Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Checks whether a specific candidate user is one of the users an assignee rule names,
    /// within a given tenant - the single check <c>IApprovalAuthorizationService</c> needs,
    /// without materializing the full resolved list.
    /// </summary>
    /// <param name="rule">The rule to check membership against.</param>
    /// <param name="tenantId">The tenant to resolve within.</param>
    /// <param name="candidate">The user to check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> if <paramref name="candidate"/> matches <paramref name="rule"/> within <paramref name="tenantId"/>.</returns>
    Task<bool> IsMemberAsync(AssigneeRule rule, Guid tenantId, UserId candidate, CancellationToken cancellationToken);

    /// <summary>
    /// Lists every tenant administrator of a tenant: each user holding <c>personas.manage</c> through a persona
    /// (never a role matched by name). Used for SLA escalation recipients.
    /// </summary>
    /// <param name="tenantId">The tenant to resolve within.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Every administrator with contact details. Empty (never null) if none.</returns>
    Task<IReadOnlyList<ResolvedAssignee>> ResolveTenantAdministratorsAsync(Guid tenantId, CancellationToken cancellationToken);
}
