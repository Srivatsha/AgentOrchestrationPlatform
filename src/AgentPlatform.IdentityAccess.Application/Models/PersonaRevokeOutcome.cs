// File: PersonaRevokeOutcome.cs
// The result shape IPersonaAssignmentStore.RevokeAsync reports back to the Application layer -
// mirrors build-approvals-hitl's ApprovalResolutionOutcome / build-projects-service's
// ProjectArchiveOutcome precedent: the store reports WHAT HAPPENED as data, never by throwing for
// an ordinary, expected outcome; PersonaAssignmentService.cs decides which of these become a thrown
// Domain exception.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>The outcome of one <see cref="Interfaces.IPersonaAssignmentStore.RevokeAsync"/> call.</summary>
public enum PersonaRevokeOutcome
{
    /// <summary>The assignment existed and was removed.</summary>
    Revoked,

    /// <summary>The user did not hold this persona in this tenant - revocation is idempotent, so
    /// this is a benign no-op, not an error.</summary>
    NotAssigned,

    /// <summary>The target role is the one literally named <c>Admin</c>, the user held it, and
    /// removing it would have left the tenant with zero Admins - rejected by the atomic Last-Admin
    /// guard. <c>PersonaAssignmentService</c> turns this into a thrown
    /// <see cref="AgentPlatform.IdentityAccess.Domain.Exceptions.LastAdminAssignmentException"/>.</summary>
    RejectedLastAdminGuard,
}
