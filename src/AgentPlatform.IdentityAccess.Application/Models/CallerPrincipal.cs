// File: CallerPrincipal.cs
// The one resolved identity of an authenticated request (build-platform-api-consolidation, spec section 20).
// Every request resolves to exactly one of two principal kinds: a USER (a person; tenant and user id from a
// validated user token, authorized through database personas) or a SERVICE (a registered machine caller such
// as the Agent Runner; a service account id and client id from a validated service token, authorized through
// the service permission set in tenancy.ServiceAccountPermissions, acting for exactly one tenant). The two
// kinds never mix: a service principal has no UserId and is never given a persona lookup, a user principal has
// no ServiceAccountId and is never given a service-permission lookup.

namespace AgentPlatform.IdentityAccess.Application.Models;

/// <summary>Who is calling: a person or a registered service.</summary>
public enum PrincipalKind
{
    /// <summary>A person, authorized through database personas.</summary>
    User = 0,

    /// <summary>A registered service account, authorized through its service permission set.</summary>
    Service = 1,
}

/// <summary>The single resolved caller of one request.</summary>
public sealed record CallerPrincipal
{
    private CallerPrincipal(PrincipalKind kind, Guid tenantId, Guid? userId, Guid? serviceAccountId, string? clientId)
    {
        Kind = kind;
        TenantId = tenantId;
        UserId = userId;
        ServiceAccountId = serviceAccountId;
        ClientId = clientId;
    }

    /// <summary>Gets which kind of caller this is.</summary>
    public PrincipalKind Kind { get; }

    /// <summary>Gets the tenant the request acts in: the user's tenant, or the service call's single acting tenant.</summary>
    public Guid TenantId { get; }

    /// <summary>Gets the user id; set for <see cref="PrincipalKind.User"/> only.</summary>
    public Guid? UserId { get; }

    /// <summary>Gets the service account id; set for <see cref="PrincipalKind.Service"/> only.</summary>
    public Guid? ServiceAccountId { get; }

    /// <summary>Gets the service client id (for example <c>agent-runner</c>); set for <see cref="PrincipalKind.Service"/> only.</summary>
    public string? ClientId { get; }

    /// <summary>Creates a user principal.</summary>
    /// <param name="tenantId">The user's tenant.</param>
    /// <param name="userId">The user id.</param>
    /// <returns>The principal.</returns>
    /// <exception cref="ArgumentException">Either id is <see cref="Guid.Empty"/>.</exception>
    public static CallerPrincipal ForUser(Guid tenantId, Guid userId)
    {
        if (tenantId == Guid.Empty || userId == Guid.Empty)
        {
            throw new ArgumentException("A user principal needs a real tenant and user id.");
        }

        return new CallerPrincipal(PrincipalKind.User, tenantId, userId, null, null);
    }

    /// <summary>Creates a service principal.</summary>
    /// <param name="tenantId">The single tenant this call acts for.</param>
    /// <param name="serviceAccountId">The registered service account id.</param>
    /// <param name="clientId">The service client id.</param>
    /// <returns>The principal.</returns>
    /// <exception cref="ArgumentException">An id is empty or the client id is blank.</exception>
    public static CallerPrincipal ForService(Guid tenantId, Guid serviceAccountId, string clientId)
    {
        if (tenantId == Guid.Empty || serviceAccountId == Guid.Empty || string.IsNullOrWhiteSpace(clientId))
        {
            throw new ArgumentException("A service principal needs a real acting tenant, service account id and client id.");
        }

        return new CallerPrincipal(PrincipalKind.Service, tenantId, null, serviceAccountId, clientId);
    }
}
