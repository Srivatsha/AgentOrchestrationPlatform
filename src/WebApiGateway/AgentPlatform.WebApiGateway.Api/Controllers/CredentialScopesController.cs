// File: CredentialScopesController.cs
// HTTP entry point of the credential PICKER of the connection wizard (build-connection-wizard W23; reduced by build-destination-simplification, owner decision 2026-11-20).
//   GET /api/v1/credential-scopes?targetType=    the catalog scopes with this tenant's Active use counts (it reads registry.AllowedCredentialScopes and connectors.ConnectionRevisions, never
//                                                the Credential Broker or a vault). Needs connectors.manage.
// The allowed-hosts routes (add, approve, remove) and the credentials.hosts.manage permission are RETIRED: a credential goes only to the destination of the connection a second person approved.
// No business logic here: the action calls ICredentialScopeCatalog. The tenant and the caller come from the validated principal (never a route value or body); a user principal only (the class
// declares the user kind, so a service principal is refused). The read declares the authenticated-only exception because its rule (connectors.manage) is answered inside the action by
// CatalogCallerGuard over the database personas (the route-enumeration allow-list records the reason). A 403 is audited by the gateway's 401/403 rule (build-platform-audit).

using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Credential scopes: the list the credential picker reads.</summary>
[ApiController]
[Route("api/v1/credential-scopes")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class CredentialScopesController : CatalogControllerBase
{
    private readonly ICredentialScopeCatalog _catalog;
    private readonly CatalogCallerGuard _guard;

    /// <summary>Creates the controller.</summary>
    /// <param name="catalog">The credential scope catalog reader.</param>
    /// <param name="guard">Resolves the caller (tenant and user from validated claims) and re-checks a permission server-side.</param>
    public CredentialScopesController(ICredentialScopeCatalog catalog, CatalogCallerGuard guard)
    {
        _catalog = catalog;
        _guard = guard;
    }

    /// <summary>Lists the catalog credential scopes with this tenant's Active use counts: the credential picker.</summary>
    /// <param name="targetType">Optional target type filter (HttpApi, Browser, Relational).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <remarks>Steps: require connectors.manage server-side (tenant from the validated claims); read the catalog; map each scope to the picker row (the retired allowed-hosts fields are fixed: bound, no warning, no entries).</remarks>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] string? targetType, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var scopes = await _catalog.ListAsync(tenantId, targetType, cancellationToken).ConfigureAwait(false);
        return Ok(scopes.Select(s => new CredentialScopeDto(s.TargetType, s.ScopeName, true, null, s.ActiveConnectionCount, Array.Empty<string>())).ToList());
    });
}
