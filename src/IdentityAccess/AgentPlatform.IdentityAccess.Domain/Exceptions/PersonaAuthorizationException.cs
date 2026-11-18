// File: PersonaAuthorizationException.cs
// Thrown by PersonaAssignmentService when the caller does not hold the "personas.manage"
// permission in the target tenant - component-technical-specification.md §18's Security checklist:
// "AssignAsync/RevokeAsync themselves require the caller to hold personas.manage - checked through
// IPermissionChecker itself, so persona management is self-hosting rather than exempt from its own
// model." Mirrors build-projects-service's ProjectAuthorizationException precedent exactly.

namespace AgentPlatform.IdentityAccess.Domain.Exceptions;

/// <summary>Thrown when a caller lacking the <c>personas.manage</c> permission attempts a
/// persona assignment write (<c>AssignAsync</c>/<c>RevokeAsync</c>).</summary>
public sealed class PersonaAuthorizationException : Exception
{
    /// <summary>The tenant the permission check was evaluated against.</summary>
    public Guid TenantId { get; }

    /// <summary>The caller who was denied.</summary>
    public Guid CallerId { get; }

    /// <summary>Creates the exception for the given denied caller.</summary>
    /// <param name="tenantId">The tenant the permission check was evaluated against.</param>
    /// <param name="callerId">The caller who was denied.</param>
    public PersonaAuthorizationException(Guid tenantId, Guid callerId)
        : base($"User '{callerId}' does not hold 'personas.manage' in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        CallerId = callerId;
    }
}
