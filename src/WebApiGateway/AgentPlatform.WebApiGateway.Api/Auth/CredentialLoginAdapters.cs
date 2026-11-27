// File: CredentialLoginAdapters.cs
// The two Api-layer adapters of "logins by name" (build-browser-connection-wizard A4) that sit on components the Gateway Api already references:
//   * PolicyBackedProjectAccess       ICredentialLoginProjectAccess over the ONE IProjectAccessPolicy (a second membership check is never written here).
//   * AssetsBackedCredentialAssetCreator   ICredentialLoginAssetCreator over the Assets service's own create-only port (IAssetCreator): a tenant-default Credential asset holding the
//                                     target type and scope name only, never a secret. The new asset's id is read back by name through the read-only asset reader.
// build-project-connections D7 and revision 3: the creator writes the new asset with the kind the caller chose (UsernamePassword, Microsoft365App or ApiCredential), tenant-wide or in a project; the project access adapter also answers who administers a project.
//   * SharedNamingLoginEntryNamer     ILoginEntryNamer over the ONE naming rule (CredentialSecretNaming) and the non-secret setting CredentialLogins:VaultEntryForm (Static or DynamicRole), so the name shown to people always follows the branch the Broker's backend takes.
// The audit adapter needs the shared audit writer, so the Platform API host composes it (CredentialLoginHost.cs). There is no vault writer: the platform never writes a login.

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.Secrets.Domain;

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

/// <summary>Builds the LOGICAL vault entry name shown to people: the ONE naming rule, in the form the Broker's backend really reads (SE-R01).</summary>
public sealed class SharedNamingLoginEntryNamer : ILoginEntryNamer
{
    private readonly VaultEntryForm _form;

    /// <summary>Creates the namer.</summary>
    /// <param name="form">The form from the non-secret setting CredentialLogins:VaultEntryForm (it must match the Broker's backend; the deployment docs say so).</param>
    public SharedNamingLoginEntryNamer(VaultEntryForm form)
    {
        _form = form;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: CredentialSecretNaming.EntryName for the form, with the caller's own tenant id; never an adapter's mount, path prefix or physical name (SE-R06).</remarks>
    public string EntryName(Guid tenantId, string targetType, string scopeName) =>
        CredentialSecretNaming.EntryName(_form, tenantId, targetType, scopeName);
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
    /// 1. Create the Credential pointer asset of the given kind, in the project when one is named, else tenant-wide; a name taken by a concurrent writer is 409 LOGIN_NAME_TAKEN; a caller without assets.manage is a 403-coded refusal.
    /// 2. Read the new asset's id back by name at the same scope (tenant filtered).
    /// </remarks>
    public async Task<Guid> CreateAsync(Guid tenantId, string name, string targetType, string scopeName, Guid? projectId, string kind, CancellationToken cancellationToken)
    {
        try
        {
            await _creator.CreateCredentialPointerAsync(name, projectId, targetType, scopeName, kind).ConfigureAwait(false);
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
