// File: PermissionCheckerAdapters.cs
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules). build-projects-service,
// build-queues-service, and build-assets-service each shipped their own local IPermissionChecker
// mirror interface (byte-identical signature to build-identity-access-service's canonical one),
// because none of them knew at build time whether or in what order the others would ship - the
// documented, Architect-accepted judgment call every one of those chunks' own IPermissionChecker.cs
// header flags for "reconcile once the real seam ships." This is that reconciliation: three trivial
// adapters, each implementing one chunk's local interface by delegating every call, unchanged, to
// the one real AgentPlatform.IdentityAccess.Infrastructure.Persistence.EfPermissionChecker this
// Gateway registers as the canonical IdentityAccess.Application.Interfaces.IPermissionChecker.
// None of the four chunks' own source was touched to do this - the composition root is where
// independently-built components are supposed to meet.

namespace AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;

using IdentityAccessPermissionChecker = AgentPlatform.IdentityAccess.Application.Interfaces.IPermissionChecker;

/// <summary>Bridges <see cref="AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker"/>
/// to the real, canonical Identity &amp; Access implementation.</summary>
public sealed class ProjectsPermissionCheckerAdapter : AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker
{
    private readonly IdentityAccessPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The real, canonical permission checker this adapter delegates to.</param>
    public ProjectsPermissionCheckerAdapter(IdentityAccessPermissionChecker real) => _real = real;

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}

/// <summary>Bridges <see cref="AgentPlatform.QueuesService.Application.Interfaces.IPermissionChecker"/>
/// to the real, canonical Identity &amp; Access implementation.</summary>
public sealed class QueuesPermissionCheckerAdapter : AgentPlatform.QueuesService.Application.Interfaces.IPermissionChecker
{
    private readonly IdentityAccessPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The real, canonical permission checker this adapter delegates to.</param>
    public QueuesPermissionCheckerAdapter(IdentityAccessPermissionChecker real) => _real = real;

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}

/// <summary>Bridges <see cref="AgentPlatform.AssetsService.Application.Interfaces.IPermissionChecker"/>
/// to the real, canonical Identity &amp; Access implementation.</summary>
public sealed class AssetsPermissionCheckerAdapter : AgentPlatform.AssetsService.Application.Interfaces.IPermissionChecker
{
    private readonly IdentityAccessPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The real, canonical permission checker this adapter delegates to.</param>
    public AssetsPermissionCheckerAdapter(IdentityAccessPermissionChecker real) => _real = real;

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}

/// <summary>Bridges <see cref="AgentPlatform.AgentCatalog.Application.Interfaces.IPermissionChecker"/>
/// (build-agent-catalog) to the real, canonical Identity &amp; Access implementation.</summary>
public sealed class AgentCatalogPermissionCheckerAdapter : AgentPlatform.AgentCatalog.Application.Interfaces.IPermissionChecker
{
    private readonly IdentityAccessPermissionChecker _real;

    /// <summary>Creates the adapter.</summary>
    /// <param name="real">The real, canonical permission checker this adapter delegates to.</param>
    public AgentCatalogPermissionCheckerAdapter(IdentityAccessPermissionChecker real) => _real = real;

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _real.HasPermissionAsync(tenantId, userId, permissionCode);
}

/// <summary>Bridges <see cref="AgentPlatform.QueuesService.Application.Interfaces.IServicePrincipalPermissionChecker"/> (build-queue-consumer) to the principal-aware checker of
/// Identity &amp; Access, so the queue consumer is answered from the service permission set (tenancy.ServiceAccountPermissions, active account only) and never from personas.</summary>
public sealed class QueuesServicePrincipalPermissionAdapter : AgentPlatform.QueuesService.Application.Interfaces.IServicePrincipalPermissionChecker
{
    private readonly AgentPlatform.IdentityAccess.Application.Interfaces.IPrincipalPermissionChecker _principals;

    /// <summary>Creates the adapter.</summary>
    /// <param name="principals">The principal-aware permission checker.</param>
    public QueuesServicePrincipalPermissionAdapter(AgentPlatform.IdentityAccess.Application.Interfaces.IPrincipalPermissionChecker principals) => _principals = principals;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Refuse anything that is not a svc. code or has an empty id (fail closed, no lookup).
    /// 2. Build a service principal for (tenant, account) and ask the principal-aware checker; the client id is informational only (the lookup is by account id).
    /// </remarks>
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid serviceAccountId, string permissionCode)
    {
        if (tenantId == Guid.Empty || serviceAccountId == Guid.Empty || string.IsNullOrWhiteSpace(permissionCode) || !permissionCode.StartsWith("svc.", StringComparison.Ordinal))
        {
            return Task.FromResult(false);
        }

        return _principals.HasPermissionAsync(
            AgentPlatform.IdentityAccess.Application.Models.CallerPrincipal.ForService(tenantId, serviceAccountId, "service-account"),
            permissionCode);
    }
}
