// File: RelationalConnectionsController.cs
// HTTP entry points of the relational (SQL Server) connection wizard (build-connection-wizard part B; connection-wizard.md 5.6.2 and 5.6.4; controls W38 to W40). No business logic here: every
// action calls IRelationalWizardService and CatalogControllerBase turns its exceptions into status codes. The Platform API NEVER connects to a customer database: Test and Discover are
// job rows (ids only) that the Runner claims and runs in the execution zone. Routes (all user principals; a missing and a foreign id return the same 404):
//   GET  api/v1/connections/{connectionId}/revisions/{revisionId}/relational-details   the typed details of a revision (agents.view): no secret field exists (W39)
//   PUT  api/v1/connections/{connectionId}/draft/relational-details                    save the Draft revision's details (connectors.manage; Draft only; policy-checked; a contributor save)
//   POST api/v1/connections/{connectionId}/relational-jobs                             request a Test or Discover job { kind: "test" | "discover" } (connectors.manage), 202
//   GET  api/v1/connections/{connectionId}/relational-jobs/{jobId}                     poll a job (agents.view): status, plain-language result, warnings, and the tick-box items of a finished Discover

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.WebApiGateway.Api.Audit;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Relational connection details and the Test and Discover jobs of the wizard.</summary>
[ApiController]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class RelationalConnectionsController : CatalogControllerBase
{
    private readonly IRelationalWizardService _relational;

    /// <summary>Creates the controller.</summary>
    /// <param name="relational">The relational wizard service.</param>
    public RelationalConnectionsController(IRelationalWizardService relational) => _relational = relational;

    /// <summary>Reads the details of a revision of the connection. 404 for a foreign, missing or detail-less one.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="revisionId">The revision id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connections/{connectionId:guid}/revisions/{revisionId:guid}/relational-details")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetDetails(Guid connectionId, Guid revisionId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _relational.GetDetailsAsync(connectionId, revisionId, cancellationToken).ConfigureAwait(false)));

    /// <summary>Saves the details of the connection's Draft revision. 200 with the normalised details; 400 CONNECTION_INVALID with stable codes; 409 when there is no Draft revision or the connection is not SQL Server.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The details (server, port, database, encryptMode, trustServerCertificate, readIntent, costGuardMode, costGuardLimit); there is no user or password member.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited(GatewayAuditEventTypes.ConnectionDraftSaved, Variant = "relational")]
    [HttpPut("api/v1/connections/{connectionId:guid}/draft/relational-details")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> PutDraftDetails(Guid connectionId, [FromBody] RelationalDetailsInput request, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _relational.PutDraftDetailsAsync(connectionId, request, cancellationToken).ConfigureAwait(false)));

    /// <summary>Requests a relational Test or Discover job for the connection's Draft (else Active) revision. 202 with the Pending job; poll the job route. 409 when a job is already open, 429 above the rate limits.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="request">The kind: test or discover.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [Audited("connectors.discovery.requested")]
    [HttpPost("api/v1/connections/{connectionId:guid}/relational-jobs")]
    [Authorize(Policy = AuthorizationPolicyNames.CanManageConnectors)]
    public Task<IActionResult> RequestJob(Guid connectionId, [FromBody] RelationalJobHttpRequest request, CancellationToken cancellationToken) => RunAsync(async () =>
    {
        var job = await _relational.RequestJobAsync(connectionId, request?.Kind ?? string.Empty, cancellationToken).ConfigureAwait(false);
        return Accepted($"/api/v1/connections/{connectionId}/relational-jobs/{job.JobId}", job);
    });

    /// <summary>Reads a job: Pending, Running, Completed, Failed or Expired, with the plain-language result and the Discover items. 404 for a foreign, missing or another connection's job.</summary>
    /// <param name="connectionId">The connection id.</param>
    /// <param name="jobId">The job id.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    [HttpGet("api/v1/connections/{connectionId:guid}/relational-jobs/{jobId:guid}")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public Task<IActionResult> GetJob(Guid connectionId, Guid jobId, CancellationToken cancellationToken) => RunAsync(async () =>
        Ok(await _relational.GetJobAsync(connectionId, jobId, cancellationToken).ConfigureAwait(false)));
}
