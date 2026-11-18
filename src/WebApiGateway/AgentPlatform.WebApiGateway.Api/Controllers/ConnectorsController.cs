// File: ConnectorsController.cs
// HTTP entry point for the connector operations catalog (build-connector-operations-catalog). It sits beside
// ConnectorCatalogController (api/v1/connector-catalog, the palette read gated on workflows.view) because the
// Agent Hub and the tool editor are agents.view surfaces. GET only: the catalog rows are owned by migrations and
// nothing here writes them. The registry rows carry a nullable TenantId (NULL = platform built-in); these reads return
// built-ins only (TenantId IS NULL, fail closed) in the Agent Toolkit's catalog store. A later tenant-custom connector will use
// TenantId IS NULL OR TenantId = the caller's tenant, taken from the principal. The caller is a validated user holding agents.view. No logic lives here: the Agent Toolkit's
// IConnectorOperationCatalogService validates the filters and reads through its catalog store.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AgentPlatform.WebApiGateway.Api.Controllers;

/// <summary>Read-only connector catalog with operation counts and per-connector operations.</summary>
[ApiController]
[Route("api/v1/connectors")]
[AuthorizeCaller(PrincipalKind.User)]
public sealed class ConnectorsController : ControllerBase
{
    private readonly IConnectorOperationCatalogService _catalog;

    /// <summary>Creates the controller.</summary>
    /// <param name="catalog">The Agent Toolkit's operations catalog service.</param>
    public ConnectorsController(IConnectorOperationCatalogService catalog) => _catalog = catalog;

    /// <summary>Lists every connector with its platform features and operation counts.</summary>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with one summary per connector.</returns>
    [HttpGet]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public async Task<IActionResult> List(CancellationToken cancellationToken)
    {
        var connectors = await _catalog.ListConnectorsAsync(cancellationToken).ConfigureAwait(false);
        return Ok(connectors.Select(c => new ConnectorSummaryHttpDto(
            c.ConnectorType, c.DisplayName, c.Version, c.PlatformFeatures, c.TotalOperations, c.AvailableOperations, c.PlannedOperations,
            c.EngineType, c.Source)).ToArray());
    }

    /// <summary>Lists one connector's operations with their schemas, filtered by category, status and search text.</summary>
    /// <param name="type">The connector type key.</param>
    /// <param name="category">Optional exact category.</param>
    /// <param name="status">Optional "Available" or "Planned".</param>
    /// <param name="search">Optional text matched against key, name, category and description.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>200 with the operations; 404 for an unknown connector; 400 for an invalid status or an over-long search.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Ask the service, which parses the filters (a bad one is an ArgumentException, answered 400 with a fixed message).
    /// 2. A null result means the connector is not registered: 404.
    /// 3. Read the connector's summary for its engine type and source (both read-only), and map the Domain operations to the wire shape with enum names as text.
    /// </remarks>
    [HttpGet("{type}/operations")]
    [Authorize(Policy = AuthorizationPolicyNames.CanViewAgent)]
    public async Task<IActionResult> ListOperations(
        string type, [FromQuery] string? category, [FromQuery] string? status, [FromQuery] string? search, CancellationToken cancellationToken)
    {
        IReadOnlyList<AgentPlatform.AgentToolkit.Domain.Entities.ConnectorOperation>? operations;
        try
        {
            operations = await _catalog.ListOperationsAsync(type, category, status, search, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException ex)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "The request is invalid.", detail: ex.Message.Split('(')[0].Trim());
        }

        if (operations is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");
        }

        var connector = await _catalog.GetConnectorAsync(type, cancellationToken).ConfigureAwait(false);
        if (connector is null)
        {
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "The requested item was not found.");
        }

        return Ok(new ConnectorOperationsHttpResponse(
            type,
            operations.Select(o => new ConnectorOperationHttpDto(
                o.ConnectorType, o.OperationKey, o.DisplayName, o.Category, o.Description, o.InputSchemaJson, o.OutputSchemaJson,
                o.SideEffect.ToString(), o.CredentialScopeHint, o.Risk.ToString(), o.Status.ToString(), o.MinConnectorVersion, o.IsInternal)).ToArray(),
            connector.EngineType,
            connector.Source));
    }
}
