// File: IPersonaAssignmentStore.cs
// Internal write port (not part of component spec §18's public contract) over the tenant-scoped
// ASSIGNMENT table, tenancy.TenantUserRoles. See EfPersonaAssignmentStore.cs for the real
// implementation's atomic-transaction, Last-Admin-guard discipline - every method here is
// deliberately phrased as "what happened" (an outcome), never a thrown exception for an ordinary,
// expected outcome like "already assigned" or "not currently assigned" - the Application-layer
// PersonaAssignmentService decides which outcomes become a thrown Domain exception.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

using AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Persistence port for <c>tenancy.TenantUserRoles</c> writes.</summary>
public interface IPersonaAssignmentStore
{
    /// <summary>Idempotently grants <paramref name="roleId"/> to <paramref name="userId"/> within
    /// <paramref name="tenantId"/> - a single atomic conditional insert; calling this twice for the
    /// same triple is a benign no-op, never a duplicate-key failure.</summary>
    Task AssignAsync(Guid tenantId, Guid userId, Guid roleId);

    /// <summary>Attempts to revoke <paramref name="roleId"/> from <paramref name="userId"/> within
    /// <paramref name="tenantId"/>, applying the Last-Admin guard atomically when
    /// <paramref name="roleId"/> is the role literally named <c>Admin</c>. See
    /// EfPersonaAssignmentStore.cs for the real transaction/locking discipline this guarantees.</summary>
    Task<PersonaRevokeOutcome> RevokeAsync(Guid tenantId, Guid userId, Guid roleId);
}
