// File: LinkPairProvenanceRule.cs
// The pure rule of build-project-connections D9 SE-P01 (pair provenance), the SINGLE implementation, used by the Credential Broker at issue time and by the Platform API's link service (AgentCatalog.Application
// references this project; SE-A01: no second copy exists). The link's frozen (target type, scope name) pair may be issued only when it is one of:
//   (a) the connection's own Active pair (this case wins over every other, SE-P16: a connection whose own pair is a login added for another project keeps its links valid);
//   (b) a security.TenantCredentialScopes row whose ProjectId is the link's project;
//   (c) a TenantCredentialScopes row with ProjectId NULL (a tenant login), only through a shared (tenant-level) asset;
//   (d) a pair in no TenantCredentialScopes row, only through a shared (tenant-level) asset.
// A pair registered to ANOTHER project, or to a project when the link has none (workflows outside a project), is refused whichever asset names it. No I/O, no clock, no secret.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>Decides whether a link's frozen credential pair may be delivered to the link's project.</summary>
public static class LinkPairProvenanceRule
{
    /// <summary>Applies the rule.</summary>
    /// <param name="isConnectionActivePair">True when the pair equals the connection's own Active pair.</param>
    /// <param name="pairRegistered">True when a login registry row exists for the pair.</param>
    /// <param name="registeredProjectId">The project the registry row was added for, or null for a tenant login.</param>
    /// <param name="linkProjectId">The link's project, or null for workflows outside a project.</param>
    /// <param name="assetProjectId">The project of the Credential asset the link names, or null when the asset is shared (tenant-level) or absent.</param>
    /// <returns>True when the pair may be issued.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The connection's own Active pair is always allowed.
    /// 2. A pair with no registry row, or registered to no project, is allowed only through a shared asset (no project on the asset).
    /// 3. A pair registered to a project is allowed only when the link has a project and it is that project.
    /// </remarks>
    public static bool IsAllowed(bool isConnectionActivePair, bool pairRegistered, Guid? registeredProjectId, Guid? linkProjectId, Guid? assetProjectId)
    {
        if (isConnectionActivePair)
        {
            return true;
        }

        if (!pairRegistered || registeredProjectId is null)
        {
            return assetProjectId is null;
        }

        return linkProjectId is { } project && registeredProjectId == project;
    }
}
