// File: CapabilityTypesController.cs
// build-capabilities-17a. GET /api/v1/capability-types lists the capabilities an agent version may declare: key, name, engine, whether a connection is needed, the operations with
// their Read or Write class, and descriptions. It is a read of the code registry through ICapabilityTypeReader (no database, no tenant data), under the same policy as every agent
// read (agents.view) and for user principals only. The route /api/v1/capabilities is deliberately NOT used: it is reserved for part 2 of the capability work.

using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Lists the capability types the platform offers.</summary>
[ApiController]
[Route("api/v1/capability-types")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class CapabilityTypesController : ControllerBase
{
    private readonly ICapabilityTypeReader _types;

    /// <summary>Creates the controller.</summary>
    /// <param name="types">The registry read.</param>
    public CapabilityTypesController(ICapabilityTypeReader types) => _types = types;

    /// <summary>Lists every capability type.</summary>
    /// <returns>200 with <c>{ items: [ { key, name, description, engine, requiresConnection, supportsSecureText, operations: [ { key, sideEffect, description } ] } ] }</c>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Policy agents.view (the controller has no business logic).
    /// 2. Return the registry's list.
    /// </remarks>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public IActionResult List() => Ok(new { items = _types.List() });
}
