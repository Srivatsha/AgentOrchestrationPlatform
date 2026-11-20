// File: LlmSettingsController.cs
// Tenant-wide LLM administration: the model routing table (alias or complexity hint to an ordered chain of
// provider and real model id, with prices), the "require project keys" setting, and the tenant default
// provider keys. Permission: llm.settings.manage (CanManageLlmSettings) AND the caller must be a tenant
// administrator: migration 0037 also grants the permission to the Project Owner persona (for their own
// projects' keys), so the tenant-wide endpoints here additionally require the administrator check and
// answer 403 otherwise. The tenant always comes from the validated token. Controllers hold no business
// logic: they call the LLM Gateway's application services and map outcomes to HTTP (see LlmControllerBase).
//
// Provider keys are WRITE-ONLY: PUT stores or replaces, DELETE removes, GET returns metadata only (set?, last
// four characters, when and by whom, storage kind). No endpoint, header or error can return a key.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for tenant-wide LLM routing, settings and default provider keys.</summary>
[ApiController]
[Route("api/v1/llm")]
[Authorize(Policy = AuthorizationPolicyNames.CanManageLlmSettings)]
public sealed class LlmSettingsController : LlmControllerBase
{
    private readonly IRoutingAdminService _routing;
    private readonly ITenantLlmSettingsService _settings;
    private readonly IProviderKeyAdminService _keys;
    private readonly AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy _access;

    /// <summary>Creates the controller.</summary>
    public LlmSettingsController(
        ITenantContextAccessor tenantContext,
        IRoutingAdminService routing,
        ITenantLlmSettingsService settings,
        IProviderKeyAdminService keys,
        AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy access)
        : base(tenantContext)
    {
        _routing = routing;
        _settings = settings;
        _keys = keys;
        _access = access;
    }

    /// <summary>Lists the tenant's routes with their ordered chains.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 <see cref="RouteListHttpResponse"/>; 403 when the caller is not a tenant administrator.</returns>
    [HttpGet("routes")]
    public Task<IActionResult> ListRoutes(CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        var routes = await _routing.ListAsync(TenantId, ct).ConfigureAwait(false);
        return Ok(new RouteListHttpResponse(routes.Select(ToResponse).ToList(), LlmProviders.All));
    });

    /// <summary>Replaces the whole ordered chain of an existing route (for example, the model behind "standard").</summary>
    /// <param name="routeKind">"Alias" or "ComplexityHint" (case-insensitive).</param>
    /// <param name="routeKey">The alias or hint name.</param>
    /// <param name="request">The new chain.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 with the stored route; 400 for an invalid chain; 404 when the route does not exist; 403 for a non-administrator.</returns>
    [Audited(GatewayAuditEventTypes.RouteUpdated)]
    [HttpPut("routes/{routeKind}/{routeKey}")]
    public Task<IActionResult> PutRoute(string routeKind, string routeKey, [FromBody] PutRouteHttpRequest request, CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        var saved = await _routing.ReplaceChainAsync(TenantId, NormalizeKind(routeKind), routeKey, ToChain(request.Chain), UserId, ct).ConfigureAwait(false);
        return Ok(ToResponse(saved));
    });

    /// <summary>Creates a new route with a chain.</summary>
    /// <param name="request">Kind, key and chain.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>201 with the stored route; 400 for invalid input; 409 when the route already exists; 403 for a non-administrator.</returns>
    [Audited(GatewayAuditEventTypes.RouteCreated)]
    [HttpPost("routes")]
    public Task<IActionResult> CreateRoute([FromBody] CreateRouteHttpRequest request, CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        // build-platform-audit: the route kind as a fixed code (body strings are never harvested; a fact is identifier-checked, PA-F08).
        HttpContext.AuditFacts().Set("routeKind", NormalizeKind(request.RouteKind ?? string.Empty));
        var saved =await _routing.CreateAsync(TenantId, NormalizeKind(request.RouteKind ?? string.Empty), request.RouteKey ?? string.Empty, ToChain(request.Chain), UserId, ct).ConfigureAwait(false);
        return Created($"/api/v1/llm/routes/{saved.RouteKind}/{saved.RouteKey}", ToResponse(saved));
    });

    /// <summary>Deletes a route.</summary>
    /// <param name="routeKind">"Alias" or "ComplexityHint".</param>
    /// <param name="routeKey">The alias or hint name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>204; 404 when the route does not exist; 403 for a non-administrator.</returns>
    [Audited(GatewayAuditEventTypes.RouteDeleted)]
    [HttpDelete("routes/{routeKind}/{routeKey}")]
    public Task<IActionResult> DeleteRoute(string routeKind, string routeKey, CancellationToken ct) => AdminOnlyAsync(async () =>
        await _routing.DeleteAsync(TenantId, NormalizeKind(routeKind), routeKey, UserId, ct).ConfigureAwait(false)
            ? NoContent()
            : NotFoundProblem());

    /// <summary>Reads the tenant's LLM settings.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 <see cref="LlmSettingsHttpBody"/>.</returns>
    [HttpGet("settings")]
    public Task<IActionResult> GetSettings(CancellationToken ct) => AdminOnlyAsync(async () =>
        Ok(new LlmSettingsHttpBody(await _settings.GetRequireProjectKeysAsync(TenantId, ct).ConfigureAwait(false))));

    /// <summary>Changes the "require project keys" setting.</summary>
    /// <param name="request">The new value.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 with the stored value.</returns>
    [Audited(GatewayAuditEventTypes.LlmSettingsUpdated)]
    [HttpPut("settings")]
    public Task<IActionResult> PutSettings([FromBody] LlmSettingsHttpBody request, CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        await _settings.SetRequireProjectKeysAsync(TenantId, request.RequireProjectKeys, UserId, ct).ConfigureAwait(false);
        return Ok(new LlmSettingsHttpBody(request.RequireProjectKeys));
    });

    /// <summary>Lists the tenant default provider keys (metadata only).</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 <see cref="ProviderKeyListHttpResponse"/>.</returns>
    [Audited(GatewayAuditEventTypes.ProviderKeysViewed)]
    [HttpGet("provider-keys")]
    public Task<IActionResult> ListKeys(CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        var list = await _keys.ListAsync(new ProviderKeyScope(TenantId, null), ct).ConfigureAwait(false);
        return Ok(new ProviderKeyListHttpResponse(list.Select(ToResponse).ToList(), _keys.IsStorageConfigured));
    });

    /// <summary>Sets or replaces the tenant default key of a provider. The key is write-only.</summary>
    /// <param name="providerId">"anthropic" or "openai".</param>
    /// <param name="request">The key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 with metadata only; 400 for an invalid key or provider; 409 KeyStorageNotConfigured when the server has no secure storage.</returns>
    [Audited(GatewayAuditEventTypes.ProviderKeySet, Required = true)]
    [HttpPut("provider-keys/{providerId}")]
    public Task<IActionResult> PutKey(string providerId, [FromBody] SetProviderKeyHttpRequest request, CancellationToken ct) => AdminOnlyAsync(async () =>
    {
        // build-platform-audit (T5): REQUIRED - recorded (provider only, never the value) before the key is stored; no record, no change (503).
        await HttpContext.RequireAuditAsync(ct).ConfigureAwait(false);
        return Ok(ToResponse(await _keys.SetAsync(new ProviderKeyScope(TenantId, null), providerId, request.ApiKey ?? string.Empty, UserId, ct).ConfigureAwait(false)));
    });

    /// <summary>Deletes the tenant default key of a provider.</summary>
    /// <param name="providerId">"anthropic" or "openai".</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>204; 404 when no such key is stored.</returns>
    [Audited(GatewayAuditEventTypes.ProviderKeyDeleted)]
    [HttpDelete("provider-keys/{providerId}")]
    public Task<IActionResult> DeleteKey(string providerId, CancellationToken ct) => AdminOnlyAsync(async () =>
        await _keys.DeleteAsync(new ProviderKeyScope(TenantId, null), providerId, UserId, ct).ConfigureAwait(false)
            ? NoContent()
            : NotFoundProblem());

    /// <summary>Runs an action only for a tenant administrator and maps domain exceptions.</summary>
    /// <param name="action">The action body.</param>
    /// <returns>403 for a non-administrator; otherwise the action's result.</returns>
    private async Task<IActionResult> AdminOnlyAsync(Func<Task<IActionResult>> action)
    {
        if (!await _access.IsTenantAdministratorAsync(TenantId, UserId, HttpContext.RequestAborted).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Tenant-wide LLM settings need a tenant administrator.");
        }

        return await RunAsync(action).ConfigureAwait(false);
    }

    /// <summary>Maps the canonical route kind from a case-insensitive input; unknown input passes through to fail validation.</summary>
    private static string NormalizeKind(string kind) =>
        string.Equals(kind, "alias", StringComparison.OrdinalIgnoreCase) ? "Alias"
        : string.Equals(kind, "complexityhint", StringComparison.OrdinalIgnoreCase) ? "ComplexityHint"
        : kind;

    /// <summary>Maps wire chain entries to Application inputs; a missing chain becomes empty (validation then rejects it).</summary>
    private static IReadOnlyList<RouteChainEntryInput> ToChain(IReadOnlyList<RouteChainEntryHttpRequest>? chain) =>
        (chain ?? Array.Empty<RouteChainEntryHttpRequest>())
            .Select(e => new RouteChainEntryInput(e.ProviderId ?? string.Empty, e.ModelId ?? string.Empty, e.ContextWindowTokens, e.InputPricePer1KUsd, e.OutputPricePer1KUsd, e.Enabled ?? true))
            .ToList();

    /// <summary>Maps a route definition to its wire shape.</summary>
    private static RouteHttpResponse ToResponse(RouteDefinition route) =>
        new(route.RouteKind, route.RouteKey, route.UpdatedAt, route.UpdatedByUserId,
            route.Chain.Select((e, i) => new RouteChainEntryHttpResponse(i + 1, e.ProviderId, e.ModelId, e.ContextWindowTokens, e.InputPricePer1KUsd, e.OutputPricePer1KUsd, e.Enabled)).ToList());
}
