// File: ProjectLlmKeysController.cs
// A project's own provider keys: /api/v1/projects/{projectId}/llm/provider-keys. Permission:
// llm.settings.manage (CanManageLlmSettings), plus the per-project rule: a tenant administrator, or a Project
// Owner of THAT project (a member of the project with the Project Owner persona). The project must belong to
// the caller's tenant (IProjectReader): a missing or other-tenant project is 404, the same body for both; an
// existing project the caller may not administer is 403. The tenant and the caller come from the validated
// token. Keys are write-only: PUT sets or replaces, DELETE removes, GET returns metadata only.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Application.Interfaces;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>HTTP entry point for a project's own LLM provider keys.</summary>
[ApiController]
[Route("api/v1/projects/{projectId:guid}/llm/provider-keys")]
[Authorize(Policy = AuthorizationPolicyNames.CanManageLlmSettings)]
public sealed class ProjectLlmKeysController : LlmControllerBase
{
    private readonly IProviderKeyAdminService _keys;
    private readonly IProjectReader _projects;
    private readonly IProjectAccessPolicy _access;

    /// <summary>Creates the controller.</summary>
    public ProjectLlmKeysController(
        ITenantContextAccessor tenantContext,
        IProviderKeyAdminService keys,
        IProjectReader projects,
        IProjectAccessPolicy access)
        : base(tenantContext)
    {
        _keys = keys;
        _projects = projects;
        _access = access;
    }

    /// <summary>Lists the project's provider keys (metadata only).</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 <see cref="ProviderKeyListHttpResponse"/>; 404 for a missing or foreign project; 403 when the caller does not administer it.</returns>
    [Audited(GatewayAuditEventTypes.ProjectKeysViewed)]
    [HttpGet]
    public Task<IActionResult> List(Guid projectId, CancellationToken ct) => ForProjectAsync(projectId, async () =>
    {
        var list = await _keys.ListAsync(new ProviderKeyScope(TenantId, projectId), ct).ConfigureAwait(false);
        return Ok(new ProviderKeyListHttpResponse(list.Select(ToResponse).ToList(), _keys.IsStorageConfigured));
    }, ct);

    /// <summary>Sets or replaces the project's key for a provider. The key is write-only.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="providerId">"anthropic" or "openai".</param>
    /// <param name="request">The key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>200 with metadata only; 400 invalid key or provider; 404 or 403 as for List; 409 KeyStorageNotConfigured.</returns>
    [Audited(GatewayAuditEventTypes.ProjectKeySet, Required = true)]
    [HttpPut("{providerId}")]
    public Task<IActionResult> Put(Guid projectId, string providerId, [FromBody] SetProviderKeyHttpRequest request, CancellationToken ct) => ForProjectAsync(projectId, async () =>
    {
        // build-platform-audit (T5): REQUIRED - recorded (project and provider only, never the value) before the key is stored; no record, no change (503).
        await HttpContext.RequireAuditAsync(ct).ConfigureAwait(false);
        return Ok(ToResponse(await _keys.SetAsync(new ProviderKeyScope(TenantId, projectId), providerId, request.ApiKey ?? string.Empty, UserId, ct).ConfigureAwait(false)));
    }, ct);

    /// <summary>Deletes the project's key for a provider.</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="providerId">"anthropic" or "openai".</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>204; 404 when the project or the key does not exist; 403 when the caller does not administer the project.</returns>
    [Audited(GatewayAuditEventTypes.ProjectKeyDeleted)]
    [HttpDelete("{providerId}")]
    public Task<IActionResult> Delete(Guid projectId, string providerId, CancellationToken ct) => ForProjectAsync(projectId, async () =>
        await _keys.DeleteAsync(new ProviderKeyScope(TenantId, projectId), providerId, UserId, ct).ConfigureAwait(false)
            ? NoContent()
            : NotFoundProblem(), ct);

    /// <summary>Validates the project and the caller's rights on it, then runs the action.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The project must exist in the caller's tenant (IProjectReader is tenant-scoped); otherwise 404.
    /// 2. The caller must be a tenant administrator or an owner of this project; otherwise 403.
    /// 3. Run the action with domain exceptions mapped.
    /// </remarks>
    private async Task<IActionResult> ForProjectAsync(Guid projectId, Func<Task<IActionResult>> action, CancellationToken ct)
    {
        if (await _projects.FindAsync(projectId).ConfigureAwait(false) is null)
        {
            return NotFoundProblem();
        }

        // build-admin-users: not a member (or Admin) of the project gets the same 404 as a missing project.
        if (!await _access.CanAccessProjectAsync(TenantId, UserId, projectId, ct).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        if (!await _access.CanAdministerProjectAsync(TenantId, UserId, projectId, ct).ConfigureAwait(false))
        {
            return Problem(statusCode: StatusCodes.Status403Forbidden, title: "Managing this project's AI keys needs a tenant administrator or an owner of the project.");
        }

        return await RunAsync(action).ConfigureAwait(false);
    }
}
