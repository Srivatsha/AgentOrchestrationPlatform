// File: AgentsController.cs
// HTTP entry point for reusable Agent definitions (spec section 21). It holds no business logic: it
// resolves the tenant from the validated caller, calls IAgentCatalogReader / IAgentCatalogWriter, and
// CatalogControllerBase maps their exceptions. Authorization is a named policy on every action, each
// backed by PermissionAuthorizationHandler (database personas), and the writer re-checks the same
// permission server-side:
//   agents.view    - every read
//   agents.manage  - create, save draft, archive
//   agents.publish - publish a version (the service also applies maker-checker); the request carries
//                    the version's ETag as If-Match, so exactly the reviewed content is published
// The tenant, owner and author are never request fields. A missing record and another tenant's record
// return the identical 404. Running an agent is build-agent-invoke, not here.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Agents and their versions: list, read, create, draft, publish, archive.</summary>
[ApiController]
[Route("api/v1/agents")]
[Authorize]
public sealed class AgentsController : CatalogControllerBase
{
    private readonly IAgentCatalogReader _reader;
    private readonly IAgentCatalogWriter _writer;
    private readonly IProjectValidator _projects;
    private readonly ITenantContextAccessor _tenant;

    /// <summary>Creates the controller.</summary>
    /// <param name="reader">Catalog reads.</param>
    /// <param name="writer">Catalog writes.</param>
    /// <param name="projects">Tenant-scoped project existence, for the list filter.</param>
    /// <param name="tenant">The ambient tenant, populated from validated claims.</param>
    public AgentsController(IAgentCatalogReader reader, IAgentCatalogWriter writer, IProjectValidator projects, ITenantContextAccessor tenant)
    {
        _reader = reader;
        _writer = writer;
        _projects = projects;
        _tenant = tenant;
    }

    /// <summary>Lists the tenant's non-archived agents, optionally those of one project plus tenant-wide ones.</summary>
    /// <param name="projectId">Optional project filter; an unknown or foreign project is 404.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> List([FromQuery] Guid? projectId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        if (projectId is { } id && !await _projects.ProjectExistsAsync(id).ConfigureAwait(false))
        {
            return NotFoundProblem();
        }

        return Ok(await _reader.ListAsync(_tenant.Current.Value, projectId, cancellationToken).ConfigureAwait(false));
    });

    /// <summary>Gets one agent with all of its versions.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("{agentId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> Get(Guid agentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var detail = await _reader.GetAgentAsync(_tenant.Current.Value, agentId, cancellationToken).ConfigureAwait(false);
        return detail is null ? NotFoundProblem() : Ok(detail);
    });

    /// <summary>Gets one agent version (any status; a caller that runs it must require Published).</summary>
    /// <param name="agentVersionId">The agent version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("versions/{agentVersionId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetVersion(Guid agentVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var version = await _reader.GetVersionAsync(_tenant.Current.Value, agentVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return NotFoundProblem();
        }

        SetVersionETag(version.RowVersion);
        return Ok(version);
    });

    /// <summary>Creates an agent owned by the caller.</summary>
    /// <param name="request">The agent's project, name and description.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Create([FromBody] CreateAgentHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var agentId = await _writer.CreateAgentAsync(
            new CreateAgentRequest(request.ProjectId, request.Name ?? string.Empty, request.Description), cancellationToken).ConfigureAwait(false);
        return Created($"/api/v1/agents/{agentId}", new { agentId });
    });

    /// <summary>Saves the agent's draft: edits the current draft, or creates the next version when there is none.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="request">The draft content.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPut("{agentId:guid}/draft")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> SaveDraft(Guid agentId, [FromBody] SaveAgentDraftHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var agentVersionId = await _writer.SaveDraftVersionAsync(
            agentId,
            new AgentDraft(
                request.SystemInstructions ?? string.Empty, request.ModelAlias, request.MaxIterations, request.MaxContextTokens,
                request.ToolVersionIds ?? Array.Empty<Guid>()),
            cancellationToken).ConfigureAwait(false);
        return Ok(new { agentVersionId });
    });

    /// <summary>Publishes a draft version. The author cannot publish a version whose tools write or need a credential scope,
    /// and nobody can publish one that pins a tool version they authored that writes or needs a credential scope.</summary>
    /// <remarks>Requires an If-Match header with the version's ETag: missing is 428, malformed 400, stale 409 (nothing changes).</remarks>
    /// <param name="agentVersionId">The draft version id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost("versions/{agentVersionId:guid}/publish")]
    [Authorize(Policy = AuthorizationPolicyNames.CanPublishAgent)]
    public Task<IActionResult> Publish(Guid agentVersionId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.PublishVersionAsync(agentVersionId, ReadIfMatchToken(), cancellationToken).ConfigureAwait(false);
        return NoContent();
    });

    /// <summary>Archives an agent (idempotent). Its published versions stay readable by id.</summary>
    /// <param name="agentId">The agent id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpPost("{agentId:guid}/archive")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageAgent)]
    public Task<IActionResult> Archive(Guid agentId, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        await _writer.ArchiveAgentAsync(agentId, cancellationToken).ConfigureAwait(false);
        return NoContent();
    });
}
