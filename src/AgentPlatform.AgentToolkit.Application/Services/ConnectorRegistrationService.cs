// File: ConnectorRegistrationService.cs
// The use-case layer above IConnectorCatalogStore's raw persistence, satisfying this chunk's
// "connectors.ConnectorRegistry/ConnectorCapabilities rows registered for each implemented
// connector, matching what Studio's node palette will read" deliverable. This exists as its own
// service, rather than callers upserting through IConnectorCatalogStore directly, because it
// adds one real invariant check the store itself has no business knowing about: a catalog row
// must never exist for a connector type nothing in this process can actually construct (that
// would let Studio's node palette offer a node type that fails the instant a workflow tries to
// use it). Depends on Domain and its own Interfaces only, per the Project structure convention.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Application.Services;

/// <summary>
/// Registers a connector's catalog entry, cross-checked against the in-process
/// <see cref="IConnectorRegistry"/> so the SQL catalog and the runtime's actual resolvable
/// connector types never drift apart.
/// </summary>
public sealed class ConnectorRegistrationService : IConnectorRegistrationService
{
    private readonly IConnectorCatalogStore _catalogStore;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ILogger<ConnectorRegistrationService> _logger;

    /// <summary>Constructs the service with its two collaborators and a logger.</summary>
    /// <param name="catalogStore">The SQL-backed catalog persistence port.</param>
    /// <param name="connectorRegistry">The in-process runtime resolution port, used only to cross-check resolvability.</param>
    /// <param name="logger">Logger for registration outcomes.</param>
    public ConnectorRegistrationService(IConnectorCatalogStore catalogStore, IConnectorRegistry connectorRegistry, ILogger<ConnectorRegistrationService> logger)
    {
        _catalogStore = catalogStore;
        _connectorRegistry = connectorRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Registers (or updates) one connector's catalog entry, after confirming it is actually
    /// resolvable at runtime.
    /// </summary>
    /// <param name="definition">The validated connector definition to register.</param>
    /// <param name="ct">Cancellation for the underlying database round-trip.</param>
    /// <returns>What the store did.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no runtime registration exists for <paramref name="definition"/>'s ConnectorType.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Confirm <c>definition.ConnectorType</c> is one of the types
    ///    <see cref="IConnectorRegistry.GetRegisteredConnectorTypes"/> reports — a catalog entry
    ///    for a type nothing can construct is a configuration bug, caught here rather than
    ///    surfacing later as a confusing runtime resolution failure mid-workflow.
    /// 2. Upsert the catalog row (and its capability rows) via <see cref="IConnectorCatalogStore.UpsertAsync"/>.
    /// 3. Log the outcome at Information level, naming only the connector type and version —
    ///    never any request/response content (this chunk's connectors never log raw payloads at
    ///    a production-enabled verbosity, and a registration event carries no payload anyway).
    /// </remarks>
    public async Task<ConnectorRegistrationResult> RegisterAsync(ConnectorDefinition definition, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(definition);

        var registeredTypes = _connectorRegistry.GetRegisteredConnectorTypes();
        if (!registeredTypes.Contains(definition.ConnectorType))
        {
            throw new InvalidOperationException(
                $"Cannot register catalog entry for connector type '{definition.ConnectorType}': no runtime registration exists for it in {nameof(IConnectorRegistry)}.");
        }

        var result = await _catalogStore.UpsertAsync(definition, ct).ConfigureAwait(false);

        _logger.LogInformation(
            "Registered connector catalog entry {ConnectorType} v{Version} engine {EngineType}: {Outcome} ({CapabilityCount} platform features, {OperationCount} operations declared, {Inserted} inserted, {Updated} updated, {Bumps} schema version bumps, {NotDeclared} existing operations not declared).",
            definition.ConnectorType, definition.Version, definition.EngineType, result.Outcome, definition.Capabilities.Count,
            definition.Operations.Count, result.OperationsInserted, result.OperationsUpdated, result.SchemaVersionBumps, result.OperationsNotDeclared);
        return result;
    }
}
