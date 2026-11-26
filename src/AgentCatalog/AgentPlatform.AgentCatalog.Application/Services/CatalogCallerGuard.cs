// File: CatalogCallerGuard.cs
// The one place the writers resolve "who is calling and may they": the tenant from the ambient,
// claims-populated tenant accessor, the user from the host-populated caller accessor, and the
// permission from IPermissionChecker (database personas). Neither id ever comes from a request body.
// Every denial is logged with the code, user and tenant (OWASP A09), never with request content.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Resolves the validated caller and re-checks a permission server-side.</summary>
public sealed class CatalogCallerGuard
{
    /// <summary>Permission code: read agents, tools and versions.</summary>
    public const string AgentsView = "agents.view";

    /// <summary>Permission code: create and edit agents, archive them.</summary>
    public const string AgentsManage = "agents.manage";

    /// <summary>Permission code: publish an agent version.</summary>
    public const string AgentsPublish = "agents.publish";

    /// <summary>Permission code: create and edit tools (not publish).</summary>
    public const string ToolsManage = "tools.manage";

    /// <summary>Permission code: publish a tool version.</summary>
    public const string ToolsPublish = "tools.publish";

    /// <summary>Permission code: archive and unarchive a tool (Admin only; migration 0042).</summary>
    public const string ToolsArchive = "tools.archive";

    /// <summary>Permission code: create, edit, import, deprecate and archive connector definitions and connections; request a connection test (migration 0045).</summary>
    public const string ConnectorsManage = "connectors.manage";

    /// <summary>Permission code: publish a connector definition version and activate a connection revision (migration 0045).</summary>
    public const string ConnectorsPublish = "connectors.publish";


    private readonly ITenantContextAccessor _tenant;
    private readonly ICallerContextAccessor _caller;
    private readonly IPermissionChecker _permissions;
    private readonly ILogger<CatalogCallerGuard> _logger;

    /// <summary>Creates the guard.</summary>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    /// <param name="caller">The ambient caller, populated by the host after authentication.</param>
    /// <param name="permissions">The platform permission seam.</param>
    /// <param name="logger">Records denials.</param>
    public CatalogCallerGuard(
        ITenantContextAccessor tenant,
        ICallerContextAccessor caller,
        IPermissionChecker permissions,
        ILogger<CatalogCallerGuard> logger)
    {
        _tenant = tenant;
        _caller = caller;
        _permissions = permissions;
        _logger = logger;
    }

    /// <summary>Returns the validated caller's tenant and user WITHOUT checking a permission (build-project-connections: the project link routes decide by project access, not by a persona code).</summary>
    /// <returns>The tenant id from the validated claims and the user id the host resolved after authentication.</returns>
    public (Guid TenantId, Guid UserId) Current() => (_tenant.Current.Value, _caller.CurrentUserId);

    /// <summary>Returns the caller's tenant and user, or throws when the caller lacks <paramref name="permissionCode"/>.</summary>
    /// <param name="permissionCode">One of the code constants on this type.</param>
    /// <returns>The validated tenant id and user id.</returns>
    /// <exception cref="AgentCatalogAuthorizationException">When the permission is not held.</exception>
    public async Task<(Guid TenantId, Guid UserId)> RequireAsync(string permissionCode)
    {
        var tenantId = _tenant.Current.Value;
        var userId = _caller.CurrentUserId;
        if (!await _permissions.HasPermissionAsync(tenantId, userId, permissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Agent catalog: permission {PermissionCode} denied for user {UserId} in tenant {TenantId}.",
                permissionCode, userId, tenantId);
            throw new AgentCatalogAuthorizationException(permissionCode);
        }

        return (tenantId, userId);
    }

    /// <summary>Returns whether the user holds <paramref name="permissionCode"/> in the tenant, without throwing or logging a denial (used to explain what a caller may do, never to authorize).</summary>
    /// <param name="tenantId">The validated tenant.</param>
    /// <param name="userId">The validated caller.</param>
    /// <param name="permissionCode">One of the code constants on this type.</param>
    /// <returns>True when the permission is held.</returns>
    public Task<bool> HoldsAsync(Guid tenantId, Guid userId, string permissionCode) =>
        _permissions.HasPermissionAsync(tenantId, userId, permissionCode);

    /// <summary>Permission code the platform treats as tenant Admin (the same code approvals use to find tenant administrators).</summary>
    public const string TenantAdministrator = "personas.manage";

    /// <summary>Returns whether the user is a tenant Admin in the tenant (holds <see cref="TenantAdministrator"/> through database personas).</summary>
    /// <param name="tenantId">The validated tenant.</param>
    /// <param name="userId">The validated caller.</param>
    /// <returns>True when the user is a tenant Admin.</returns>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId) =>
        _permissions.HasPermissionAsync(tenantId, userId, TenantAdministrator);
}
