// File: AgentTemplatesController.cs
// HTTP entry point for the starter agent templates (build-starter-agents phase 1, ADR 0002 sections 2.5 and 6). It holds no business logic: it
// resolves the caller, checks project reach, and calls IAgentTemplateService; CatalogControllerBase maps the catalog's exceptions. Same style and
// guards as AgentsController:
//   GET  /api/v1/agent-templates            agents.view   list the shipped templates with their derived status (Available or Planned)
//   GET  /api/v1/agent-templates/{id}       agents.view   one template in full, for preview (instructions, schemas, tools, limits)
//   POST /api/v1/agent-templates/{id}/use   agents.manage copy the template into the caller's tenant as a DRAFT agent (never published)
// User principals only: a service principal is refused by [AuthorizeCaller(User)] like every neighbouring route. The tenant, owner and author are never
// request fields. A project the caller cannot reach answers the same 404 as a missing one. A Planned template answers 409 naming the missing engines;
// an unknown template id answers 404. Publishing the copy is the separate, normal maker-checker act on the agents routes.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>The shipped agent templates: list, preview and use.</summary>
[ApiController]
[Route("api/v1/agent-templates")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class AgentTemplatesController : CatalogControllerBase
{
    private readonly IAgentTemplateService _templates;
    private readonly CallerProjectAccess _projectAccess;

    /// <summary>Creates the controller.</summary>
    /// <param name="templates">The template service.</param>
    /// <param name="projectAccess">The caller's project access, so a project the caller cannot reach is refused like a missing one.</param>
    public AgentTemplatesController(IAgentTemplateService templates, CallerProjectAccess projectAccess)
    {
        _templates = templates;
        _projectAccess = projectAccess;
    }

    /// <summary>Lists every shipped template with its status.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with <c>{ items: [ { templateId, templateVersion, name, description, category, status, requiredEngines, missingEngines, toolNames, inputSummary, outputSummary } ] }</c>.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List(CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(new { items = await _templates.ListAsync(cancellationToken).ConfigureAwait(false) }));

    /// <summary>Gets one template in full.</summary>
    /// <param name="templateId">The template slug, for example document-extractor.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 <see cref="AgentTemplateDetail"/>; 404 for an unknown id.</returns>
    [HttpGet("{templateId}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(string templateId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _templates.GetAsync(templateId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Copies a template into the caller's tenant as a Draft agent (and its tools as drafts or reused tools). Never publishes.</summary>
    /// <param name="templateId">The template slug.</param>
    /// <param name="request">Optional name, project, model alias and limit overrides.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>201 <see cref="UseAgentTemplateResult"/>; 404 unknown template, unreachable project, or a missing or foreign connection; 409 Planned template, an unapproved or archived connection, or a missing operation (stable code); 400 invalid override, wrong connection count or engine, or an unusable Credential asset (stable code).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse (404) a project the caller cannot reach; an absent body means all defaults.
    /// 2. Call the service, which re-checks agents.manage and derives availability.
    /// 3. Answer 201 with a Location header on the new agent.
    /// </remarks>
    [Audited(GatewayAuditEventTypes.AgentTemplateUsed)]
    [HttpPost("{templateId}/use")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Use(string templateId, [FromBody] UseAgentTemplateHttpRequest? request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        request ??= new UseAgentTemplateHttpRequest(null, null, null, null, null, null, null);
        if (!await _projectAccess.CanAccessAsync(request.ProjectId, cancellationToken).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        var result = await _templates.UseAsync(
            templateId,
            new UseAgentTemplateRequest(
                request.Name, request.ProjectId, request.ModelAlias, request.MaxIterations, request.MaxContextTokens,
                request.MaxToolCallsPerResponse, request.MaxToolCallsPerNode, request.ConnectionIds, request.CredentialAsset),
            cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/agents/{result.AgentId}", result);
    });
}
