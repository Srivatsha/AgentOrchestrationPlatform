// File: CallerProjectAccess.cs
// The Gateway's per-request face of the single project-access seam (IProjectAccessPolicy). Controllers ask
// it "may the caller see this project / which projects may they see" without handling ids themselves:
// the tenant comes from the validated tenant context and the user from the validated token's subject,
// never from a request parameter. The scope is resolved once per request and cached, so a controller that
// checks several things pays for one membership read.
//
// Owner decision 2026-11-12: a user may view, run, author or chat in a project only when they are a member
// or a tenant Admin. A resource with no project ("no project") keeps today's behaviour: any tenant member
// holding the persona permission may reach it (flagged to the owner in the build-admin-users report).

namespace AgentPlatform.WebApiGateway.Api.Auth;

using System.Security.Claims;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Per-request project access for the authenticated caller.</summary>
public sealed class CallerProjectAccess
{
    private readonly IProjectAccessPolicy _policy;
    private readonly ITenantContextAccessor _tenant;
    private readonly IHttpContextAccessor _http;
    private ProjectAccessScope? _scope;

    /// <summary>Creates the per-request helper.</summary>
    /// <param name="policy">The single project-access policy.</param>
    /// <param name="tenant">The validated tenant context.</param>
    /// <param name="http">The current request, for the validated token's subject.</param>
    public CallerProjectAccess(IProjectAccessPolicy policy, ITenantContextAccessor tenant, IHttpContextAccessor http)
    {
        _policy = policy;
        _tenant = tenant;
        _http = http;
    }

    /// <summary>The caller's tenant, from the validated tenant context.</summary>
    public Guid TenantId => _tenant.Current.Value;

    /// <summary>The caller's user id from the validated token, or null when the token carries no valid subject.</summary>
    public Guid? UserId
    {
        get
        {
            var user = _http.HttpContext?.User;
            var sub = user?.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user?.FindFirst("sub")?.Value;
            return Guid.TryParse(sub, out var id) && id != Guid.Empty ? id : null;
        }
    }

    /// <summary>Resolves (once per request) the projects the caller may access.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The scope; an empty restricted scope when the token carries no subject.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Return the cached scope when this request already resolved it.
    /// 2. With no valid subject, grant nothing.
    /// 3. Otherwise ask the policy (Admin = unrestricted, else member project ids).
    /// </remarks>
    public async Task<ProjectAccessScope> GetScopeAsync(CancellationToken ct = default)
    {
        if (_scope is not null)
        {
            return _scope;
        }

        _scope = UserId is { } userId
            ? await _policy.GetAccessScopeAsync(TenantId, userId, ct).ConfigureAwait(false)
            : ProjectAccessScope.Only(Array.Empty<Guid>());
        return _scope;
    }

    /// <summary>Whether the caller may reach a resource in the given project; a null project ("no project") is always reachable.</summary>
    /// <param name="projectId">The resource's project, or null.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when reachable.</returns>
    public async Task<bool> CanAccessAsync(Guid? projectId, CancellationToken ct = default) =>
        projectId is null || (await GetScopeAsync(ct).ConfigureAwait(false)).Allows(projectId.Value);

    /// <summary>The list filter for a query: null for a tenant Admin (unfiltered), otherwise the member project ids (a resource with no project always stays visible).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Null when unrestricted, else the accessible project ids.</returns>
    public async Task<IReadOnlyCollection<Guid>?> GetListFilterAsync(CancellationToken ct = default)
    {
        var scope = await GetScopeAsync(ct).ConfigureAwait(false);
        return scope.Unrestricted ? null : scope.ProjectIds;
    }

    /// <summary>Whether the caller is a tenant administrator.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True for an administrator.</returns>
    public async Task<bool> IsAdministratorAsync(CancellationToken ct = default) =>
        (await GetScopeAsync(ct).ConfigureAwait(false)).Unrestricted;
}
