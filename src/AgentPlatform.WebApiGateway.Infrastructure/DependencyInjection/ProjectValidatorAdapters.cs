// File: ProjectValidatorAdapters.cs
// Added 2026-11-06 (build-tenant-guards). Queues and Assets each declare a local IProjectValidator
// port (same documented seam style as their local IPermissionChecker mirrors) rather than taking a
// ProjectReference on the Projects service. This is where they meet the real implementation, next to
// PermissionCheckerAdapters.cs: each adapter delegates, unchanged, to ProjectsService's real
// IProjectReader.FindAsync - the ambient-tenant-filtered lookup that returns null for both a
// nonexistent id and another tenant's id (component-technical-specification.md §15). Archived
// projects are returned by FindAsync and so count as valid; no extra rule is added here.

namespace AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;

using AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Bridges <see cref="AgentPlatform.QueuesService.Application.Interfaces.IProjectValidator"/>
/// to the real <see cref="IProjectReader"/>, and (build-admin-users) to the single project-access policy: a project the
/// caller is not a member of (and is not Admin for) is reported as not existing, so the Queues service throws the same
/// not-found it throws for a missing project. The service runs its persona permission check first, so a caller
/// without the permission still gets 403 before any project is looked at.</summary>
public sealed class QueuesProjectValidatorAdapter : AgentPlatform.QueuesService.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;
    private readonly IProjectAccessPolicy _policy;
    private readonly AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor _tenant;
    private readonly AgentPlatform.QueuesService.Application.Interfaces.ICallerContextAccessor _caller;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    /// <param name="policy">The single project-access policy.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="caller">The validated caller (the token's subject).</param>
    public QueuesProjectValidatorAdapter(
        IProjectReader reader,
        IProjectAccessPolicy policy,
        AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor tenant,
        AgentPlatform.QueuesService.Application.Interfaces.ICallerContextAccessor caller)
    {
        _reader = reader;
        _policy = policy;
        _tenant = tenant;
        _caller = caller;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A project missing or of another tenant is not found (the tenant-filtered reader).
    /// 2. Otherwise the caller must be a member of it or a tenant Admin (the access policy).
    /// </remarks>
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null
        && await _policy.CanAccessProjectAsync(_tenant.Current.Value, _caller.CurrentUserId, projectId, CancellationToken.None).ConfigureAwait(false);
}

/// <summary>Bridges <see cref="AgentPlatform.AssetsService.Application.Interfaces.IProjectValidator"/>
/// to the real <see cref="IProjectReader"/>, and (build-admin-users) to the single project-access policy: a project the
/// caller is not a member of (and is not Admin for) is reported as not existing, so every asset write or delete into
/// that project gets the same not-found a missing project gets, after the persona permission check.</summary>
public sealed class AssetsProjectValidatorAdapter : AgentPlatform.AssetsService.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;
    private readonly IProjectAccessPolicy _policy;
    private readonly AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor _tenant;
    private readonly AgentPlatform.AssetsService.Application.Interfaces.ICallerContextAccessor _caller;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    /// <param name="policy">The single project-access policy.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="caller">The validated caller (the token's subject).</param>
    public AssetsProjectValidatorAdapter(
        IProjectReader reader,
        IProjectAccessPolicy policy,
        AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor tenant,
        AgentPlatform.AssetsService.Application.Interfaces.ICallerContextAccessor caller)
    {
        _reader = reader;
        _policy = policy;
        _tenant = tenant;
        _caller = caller;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. A project missing or of another tenant is not found (the tenant-filtered reader).
    /// 2. Otherwise the caller must be a member of it or a tenant Admin (the access policy).
    /// </remarks>
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null
        && await _policy.CanAccessProjectAsync(_tenant.Current.Value, _caller.CurrentUserId, projectId, CancellationToken.None).ConfigureAwait(false);
}

/// <summary>Bridges <see cref="AgentPlatform.AgentCatalog.Application.Interfaces.IProjectValidator"/>
/// (build-agent-catalog) to the real <see cref="IProjectReader"/>.</summary>
public sealed class AgentCatalogProjectValidatorAdapter : AgentPlatform.AgentCatalog.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    public AgentCatalogProjectValidatorAdapter(IProjectReader reader) => _reader = reader;

    /// <inheritdoc />
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null;
}
