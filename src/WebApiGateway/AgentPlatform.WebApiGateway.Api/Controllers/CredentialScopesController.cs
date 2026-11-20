// File: CredentialScopesController.cs
// HTTP entry point of "allowed hosts per credential scope" (build-connection-wizard, deliverable 7; threat model connection-wizard.md 5.1.3; controls W6, W7, W23).
//   GET    /api/v1/credential-scopes?targetType=                                 catalog scopes with this tenant's binding state and entries; the credential PICKER of the wizard
//                                                                                (W23: it reads registry.AllowedCredentialScopes and the list tables, never the Credential Broker or a vault).
//                                                                                Needs connectors.manage OR credentials.hosts.manage.
//   POST   /api/v1/credential-scopes/{targetType}/{scopeName}/allowed-hosts      adds a PENDING entry (201); credentials.hosts.manage.
//   POST   /api/v1/credential-scopes/allowed-hosts/{entryId}/approve             approves it (If-Match); a DIFFERENT person than the adder (403 MAKER_CHECKER); credentials.hosts.manage.
//   DELETE /api/v1/credential-scopes/allowed-hosts/{entryId}                     removes it at once (If-Match, 204); the binding stays; credentials.hosts.manage.
// No business logic here: every action calls ICredentialHostListService. The tenant and the caller come from the validated principal (never a route value or body); a user principal
// only (the class declares the user kind, so a service principal is refused). The three write routes declare the route policy user:credentials.hosts.manage (Admin only); the picker
// read declares the authenticated-only exception because its rule is "connectors.manage OR credentials.hosts.manage", answered inside the action (the route-enumeration allow-list records
// the reason). A missing and a foreign entry id return the same 404. Failure bodies are fixed text: never the submitted host. A 403 produced by the route policy is audited by the gateway's
// 401/403 rule (build-platform-audit); every change and every service-level refusal (validation codes, MAKER_CHECKER, STALE) is audited by the service.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Credential scopes and their allowed hosts: list (picker), add, approve, remove.</summary>
[ApiController]
[Route("api/v1/credential-scopes")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class CredentialScopesController : CatalogControllerBase
{
    private readonly ICredentialHostListService _service;
    private readonly CatalogCallerGuard _guard;

    /// <summary>Creates the controller.</summary>
    /// <param name="service">The allowed-hosts service.</param>
    /// <param name="guard">Resolves the caller (tenant and user from validated claims) and re-checks a permission server-side.</param>
    public CredentialScopesController(ICredentialHostListService service, CatalogCallerGuard guard)
    {
        _service = service;
        _guard = guard;
    }

    /// <summary>Lists the catalog credential scopes with this tenant's allowed-hosts state: the credential picker and the Admin screen. Unbound scopes that Active connections use come first.</summary>
    /// <param name="targetType">Optional target type filter (HttpApi, Browser, Relational).</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    public Task<IActionResult> List([FromQuery] string? targetType, CancellationToken cancellationToken) => RunHostsAsync(async () =>
    {
        var actor = await RequireEitherAsync().ConfigureAwait(false);
        var scopes = await _service.ListAsync(actor, targetType, cancellationToken).ConfigureAwait(false);
        return Ok(scopes.Select(ToDto).ToList());
    });

    /// <summary>Adds an allowed host to a scope. It is Pending: it changes nothing until a different person with credentials.hosts.manage approves it. 201 with the entry and its ETag.</summary>
    /// <param name="targetType">The scope's target type.</param>
    /// <param name="scopeName">The scope's name.</param>
    /// <param name="request">The host text and optional port.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("credentials.allowed-host.added")]
    [HttpPost("{targetType}/{scopeName}/allowed-hosts")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageCredentialHosts)]
    public Task<IActionResult> Add(string targetType, string scopeName, [FromBody] AddAllowedHostHttpRequest request, CancellationToken cancellationToken) => RunHostsAsync(async () =>
    {
        var actor = await RequireManageAsync().ConfigureAwait(false);
        var entry = await _service.AddAsync(actor, targetType, scopeName, request?.Host ?? string.Empty, request?.Port, cancellationToken).ConfigureAwait(false);
        SetVersionETag(entry.RowVersion);
        return Created($"/api/v1/credential-scopes/allowed-hosts/{entry.EntryId}", ToDto(entry));
    });

    /// <summary>Approves a Pending entry. If-Match is the entry's row version; the adder gets 403 MAKER_CHECKER; a stale token is 409.</summary>
    /// <param name="entryId">The entry id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("credentials.allowed-host.approved")]
    [HttpPost("allowed-hosts/{entryId:guid}/approve")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageCredentialHosts)]
    public Task<IActionResult> Approve(Guid entryId, CancellationToken cancellationToken) => RunHostsAsync(async () =>
    {
        var actor = await RequireManageAsync().ConfigureAwait(false);
        var entry = await _service.ApproveAsync(actor, entryId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        SetVersionETag(entry.RowVersion);
        return Ok(ToDto(entry));
    });

    /// <summary>Removes an entry at once (one person; it only narrows). If-Match is required. The scope stays bound: a bound scope with no entries refuses every host.</summary>
    /// <param name="entryId">The entry id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("credentials.allowed-host.removed")]
    [HttpDelete("allowed-hosts/{entryId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageCredentialHosts)]
    public Task<IActionResult> Remove(Guid entryId, CancellationToken cancellationToken) => RunHostsAsync(async () =>
    {
        var actor = await RequireManageAsync().ConfigureAwait(false);
        await _service.RemoveAsync(actor, entryId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Resolves the caller and re-checks credentials.hosts.manage server-side (the route policy has already required it).</summary>
    private async Task<CredentialHostActor> RequireManageAsync()
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.CredentialHostsManage).ConfigureAwait(false);
        return new CredentialHostActor(tenantId, userId);
    }

    /// <summary>Requires connectors.manage OR credentials.hosts.manage (the picker is read by whoever builds connections and by whoever manages hosts).</summary>
    private async Task<CredentialHostActor> RequireEitherAsync()
    {
        try
        {
            var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
            return new CredentialHostActor(tenantId, userId);
        }
        catch (AgentCatalogAuthorizationException)
        {
            var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.CredentialHostsManage).ConfigureAwait(false);
            return new CredentialHostActor(tenantId, userId);
        }
    }

    /// <summary>Runs an action and maps the allowed-hosts service's refusals (and the catalog's) to problem responses.</summary>
    private async Task<IActionResult> RunHostsAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await RunAsync(action).ConfigureAwait(false);
        }
        catch (CredentialHostException ex)
        {
            var status = ex.Kind switch
            {
                CredentialHostErrorKind.NotFound => StatusCodes.Status404NotFound,
                CredentialHostErrorKind.MakerChecker => StatusCodes.Status403Forbidden,
                CredentialHostErrorKind.Conflict => StatusCodes.Status409Conflict,
                CredentialHostErrorKind.PreconditionRequired => StatusCodes.Status428PreconditionRequired,
                _ => StatusCodes.Status400BadRequest,
            };
            if (ex.Kind == CredentialHostErrorKind.NotFound)
            {
                return NotFoundProblem(); // the one body for every missing or foreign item
            }

            var problem = ProblemDetailsFactory.CreateProblemDetails(HttpContext, statusCode: status, title: ex.Message);
            problem.Extensions["code"] = ex.Code;
            return new ObjectResult(problem) { StatusCode = status };
        }
    }

    /// <summary>Maps an allowed-host entry to its response body.</summary>
    private static AllowedHostEntryDto ToDto(CredentialHostEntryRecord e) =>
        new(e.EntryId, e.Pattern.Name, e.Pattern.Port, e.Pattern.IsWildcard, e.Status, e.AddedBy, e.AddedAt, e.ApprovedBy, e.ApprovedAt, e.RowVersion);

    /// <summary>Maps a credential scope with its entries to its response body.</summary>
    private static CredentialScopeDto ToDto(CredentialScopeView v) =>
        new(v.TargetType, v.ScopeName, v.IsBound, v.Warning, v.ActiveConnectionCount, v.Entries.Select(ToDto).ToList());
}
