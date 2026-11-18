// File: AssetAuthorizationException.cs
// Thrown by AssetWriterService when the caller does not hold the "assets.manage" permission in
// their own ambient tenant - component-technical-specification.md §17's Security checklist:
// "IAssetWriter mutations require assets.manage, checked through IPermissionChecker (§18)."
// Mirrors build-projects-service's ProjectAuthorizationException.cs exactly for the identical
// class of problem.

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when a caller lacking the <c>assets.manage</c> permission attempts an
/// <c>IAssetWriter</c> mutation.</summary>
public sealed class AssetAuthorizationException : Exception
{
    /// <summary>The tenant the permission check was evaluated against.</summary>
    public Guid TenantId { get; }

    /// <summary>The caller who was denied.</summary>
    public Guid UserId { get; }

    /// <summary>Creates the exception for the given denied caller.</summary>
    /// <param name="tenantId">The tenant the permission check was evaluated against.</param>
    /// <param name="userId">The caller who was denied.</param>
    public AssetAuthorizationException(Guid tenantId, Guid userId)
        : base($"User '{userId}' does not hold 'assets.manage' in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        UserId = userId;
    }
}
