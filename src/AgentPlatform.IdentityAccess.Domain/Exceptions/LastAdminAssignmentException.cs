// File: LastAdminAssignmentException.cs
// The named exception for this chunk's own Last-Admin guard (component spec §18's Security
// checklist: "A user can never revoke the last Admin-persona assignment in a tenant that would
// leave it with zero Admins - an explicit guard keyed on the literal role name Admin, not an
// accident of the generic revoke path"). Thrown by PersonaAssignmentService when
// IPersonaAssignmentStore.RevokeAsync reports PersonaRevokeOutcome.RejectedLastAdminGuard - see
// that store's own header for how the rejection itself is decided atomically against the real
// table, never via a separate, racy read-then-decide step in this exception's own caller.

namespace AgentPlatform.IdentityAccess.Domain.Exceptions;

/// <summary>Thrown when a <c>RevokeAsync</c> call would leave a tenant with zero remaining holders
/// of the role literally named <c>Admin</c>.</summary>
public sealed class LastAdminAssignmentException : Exception
{
    /// <summary>The tenant that would have been left with zero Admins.</summary>
    public Guid TenantId { get; }

    /// <summary>The user whose sole remaining Admin assignment the caller attempted to revoke.</summary>
    public Guid UserId { get; }

    /// <summary>Creates the exception for the given rejected revoke attempt.</summary>
    /// <param name="tenantId">The tenant that would have been left with zero Admins.</param>
    /// <param name="userId">The user whose sole remaining Admin assignment was targeted.</param>
    public LastAdminAssignmentException(Guid tenantId, Guid userId)
        : base($"Cannot revoke the Admin persona from user '{userId}': they are the sole remaining Admin in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        UserId = userId;
    }
}
