// File: CredentialLoginAdapters.cs
// The two Api-layer adapters of "logins by name" (build-browser-connection-wizard A4) that sit on components the Gateway Api already references:
//   * PolicyBackedProjectAccess       ICredentialLoginProjectAccess over the ONE IProjectAccessPolicy (a second membership check is never written here).
//   * AssetsBackedCredentialAssetCreator   ICredentialLoginAssetCreator over the Assets service's own create-only port (IAssetCreator): a tenant-default Credential asset holding the
//                                     target type and scope name only, never a secret. The new asset's id is read back by name through the read-only asset reader.
// build-project-connections D7: the creator writes the new asset with kind UsernamePassword, tenant-wide or in a project; the project access adapter also answers who administers a project.
// The vault and the audit adapters need the Secrets seam and the shared audit writer, so the Platform API host composes them (CredentialLoginHost.cs).

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.ProjectsService.Application.Interfaces;

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Answers project reach for the login routes through the single project-access policy.</summary>
public sealed class PolicyBackedProjectAccess : ICredentialLoginProjectAccess
{
    private readonly IProjectAccessPolicy _policy;

    /// <summary>Creates the adapter.</summary>
    /// <param name="policy">The single project-access policy.</param>
    public PolicyBackedProjectAccess(IProjectAccessPolicy policy)
    {
        _policy = policy;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: ask IProjectAccessPolicy.CanAccessProjectAsync (an Admin, or a member; missing, foreign and not-a-member are all false).</remarks>
    public Task<bool> CanAccessAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        _policy.CanAccessProjectAsync(tenantId, userId, projectId, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: ask IProjectAccessPolicy.CanAdministerProjectAsync (a tenant Admin, or a Project Owner member of that project).</remarks>
    public Task<bool> CanAdministerAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken cancellationToken) =>
        _policy.CanAdministerProjectAsync(tenantId, userId, projectId, cancellationToken);
}

/// <summary>Creates the tenant-default Credential asset of a login through the Assets service.</summary>
public sealed class AssetsBackedCredentialAssetCreator : ICredentialLoginAssetCreator
{
    private readonly IAssetCreator _creator;
    private readonly ICredentialLoginAssetReader _reader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="creator">The Assets service's create-only port (permission check and project validation are its own).</param>
    /// <param name="reader">The read-only asset reader (to read the new id back).</param>
    public AssetsBackedCredentialAssetCreator(IAssetCreator creator, ICredentialLoginAssetReader reader)
    {
        _creator = creator;
        _reader = reader;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Create the Credential pointer asset of kind UsernamePassword, in the project when one is named, else tenant-wide; a name taken by a concurrent writer is 409 LOGIN_NAME_TAKEN; a caller without assets.manage is a 403-coded refusal.
    /// 2. Read the new asset's id back by name at the same scope (tenant filtered).
    /// </remarks>
    public async Task<Guid> CreateAsync(Guid tenantId, string name, string targetType, string scopeName, Guid? projectId, CancellationToken cancellationToken)
    {
        try
        {
            await _creator.CreateCredentialPointerAsync(name, projectId, targetType, scopeName, "UsernamePassword").ConfigureAwait(false);
        }
        catch (AssetAlreadyExistsException)
        {
            throw new CredentialLoginException("LOGIN_NAME_TAKEN", 409, "A shared asset with this name already exists. Choose another login name.");
        }
        catch (AssetAuthorizationException)
        {
            throw new CredentialLoginException("LOGIN_ASSET_FORBIDDEN", 403, "Creating the login asset needs the assets.manage permission.");
        }

        return await _reader.FindAssetIdAsync(tenantId, projectId, name, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The new Credential asset was not found.");
    }
}
