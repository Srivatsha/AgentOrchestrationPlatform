// File: ConnectorCatalogController.cs
// HTTP entry point for Studio's node palette. Added under Architect decision (3) of
// build-agent-studio-ui's dispatch brief: no such endpoint existed anywhere in the spec, but
// Studio's palette must reflect the real, seeded connectors.ConnectorRegistry rows rather than a
// hardcoded list - this controller translates HTTP <-> the Agent Toolkit's own, already-Approved
// IConnectorCatalogStore.GetAllAsync, exactly like RunsController translates HTTP <->
// IWorkflowRunService. No business logic lives here, and no connectors.* table is ever written
// through this controller (GET only).

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Read-only HTTP entry point over the Agent Toolkit's connector catalog.</summary>
[ApiController]
[Route("api/v1/connector-catalog")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectorCatalogController : ControllerBase
{
    /// <summary>The real, already-Approved Agent Toolkit catalog store this controller delegates to - never re-implemented here.</summary>
    private readonly IConnectorCatalogStore _catalogStore;

    /// <summary>Creates the controller over the Agent Toolkit's real catalog store.</summary>
    /// <param name="catalogStore">The real, already-Approved <see cref="IConnectorCatalogStore"/> - resolved to <c>EfConnectorCatalogStore</c> at the composition root.</param>
    public ConnectorCatalogController(IConnectorCatalogStore catalogStore)
    {
        _catalogStore = catalogStore;
    }

    /// <summary>
    /// Reads every connector currently registered in the real catalog, for Studio's node palette.
    /// </summary>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting for the read.</param>
    /// <returns>200 with every registered connector and its declared capabilities.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Call the real IConnectorCatalogStore.GetAllAsync - the same store
    ///    build-agent-toolkit's own startup registration path writes through, so this always
    ///    reflects what that component actually implements, never a hardcoded list.
    /// 2. Map each Domain ConnectorDefinition to its wire DTO, converting the capability enum set
    ///    to strings at this one boundary (mirrors EfConnectorCatalogStore's own enum&lt;-&gt;string
    ///    boundary on the persistence side).
    /// 3. This endpoint is deliberately unscoped by caller tenant - it serves the platform built-in connectors only
    ///    (connectors.ConnectorRegistry rows with TenantId NULL; a row owned by a tenant is never returned, failing closed),
    ///    exactly like registry.WorkflowPromotions' read in EfPromotedWorkflowVersionResolver is
    ///    the one tenant-agnostic read that component performs.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanReadConnectorCatalog)]
    public async Task<IActionResult> GetCatalog(CancellationToken cancellationToken)
    {
        var connectors = await _catalogStore.GetAllAsync(cancellationToken).ConfigureAwait(false);

        var response = new ConnectorCatalogHttpResponse(
            connectors
                .Select(c => new ConnectorCatalogEntryHttpDto(
                    c.ConnectorType,
                    c.DisplayName,
                    c.Version,
                    c.Capabilities.Select(cap => cap.ToString()).ToArray()))
                .ToArray());

        return Ok(response);
    }
}
