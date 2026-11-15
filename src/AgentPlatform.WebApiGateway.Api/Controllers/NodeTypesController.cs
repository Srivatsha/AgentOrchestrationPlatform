// File: NodeTypesController.cs
// HTTP entry point for the node type reference (build-connector-operations-catalog). GET only: the descriptors are
// static data built into the Runner's Application layer (AgentRunner.Application.NodeTypes) and describe what the
// Runner's executors read. Node types are never editable at run time; extension is by code, following
// docs/extending-node-types-and-connectors.md. The list is global platform metadata built into code (it is not read from the
// connector registry table, so TenantId does not apply), served to any caller holding agents.view. No logic lives here.

using AgentPlatform.AgentRunner.Application.NodeTypes;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Read-only node type descriptors for Workflow Studio and the Agent Hub.</summary>
[ApiController]
[Route("api/v1/node-types")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class NodeTypesController : ControllerBase
{
    private readonly INodeTypeCatalog _catalog;

    /// <summary>Creates the controller.</summary>
    /// <param name="catalog">The node type descriptor catalog.</param>
    public NodeTypesController(INodeTypeCatalog catalog) => _catalog = catalog;

    /// <summary>Lists every node type with its properties, outputs, retry and failure behaviour, limits and an example.</summary>
    /// <returns>200 with the descriptors in palette order. The Domain records are the wire shape: they hold only descriptive text.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public IActionResult List() => Ok(_catalog.GetAll());
}
