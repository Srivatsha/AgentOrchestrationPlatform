// File: IConnectorCatalogStore.cs
// The persistence port behind connectors.ConnectorRegistry/ConnectorCapabilities
// (data-model-specification.md §4.7/§8.7) - what Studio's node palette ultimately reads. Kept
// separate from IConnectorRegistry (the in-process runtime resolver) per the ISP split already
// documented on that file.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Domain.Entities;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Reads and writes the SQL-backed connector catalog: connectors.ConnectorRegistry and its
/// normalized connectors.ConnectorCapabilities rows.
/// </summary>
public interface IConnectorCatalogStore
{
    /// <summary>
    /// Registers a connector implementation in the catalog, or updates its existing row if a
    /// connector with the same <c>ConnectorType</c> is already registered (the DB enforces
    /// ConnectorType as UNIQUE, so this must never attempt a blind insert).
    /// </summary>
    /// <param name="definition">The validated connector definition to register.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>What the registration did; see <see cref="ConnectorRegistrationResult"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="definition"/> is null.</exception>
    /// <remarks>
    /// Only rows with Source = 'Builtin' are written. A row owned by a migration or a tenant definition is left alone
    /// (<see cref="ConnectorRegistrationOutcome.SkippedNotBuiltin"/>). Nothing is ever deleted.
    /// </remarks>
    Task<ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct);

    /// <summary>Reads every connector currently registered in the catalog, with their declared capabilities.</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>Every registered <see cref="ConnectorDefinition"/>.</returns>
    Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct);

    /// <summary>Reads one connector's catalog entry by its type key, if registered.</summary>
    /// <param name="connectorType">The connector type key to look up.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The matching <see cref="ConnectorDefinition"/>, or <c>null</c> if not registered.</returns>
    Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct);

    /// <summary>Reads every connector with its platform features and operation counts (connectors.ConnectorOperations, migration 0044).</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>One summary per registered connector, ordered by display name.</returns>
    Task<IReadOnlyList<ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct);

    /// <summary>Reads one connector's operations, filtered, in display order.</summary>
    /// <param name="connectorType">The connector type key.</param>
    /// <param name="filter">Category, status and search filters (all optional).</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The matching operations, or <c>null</c> when the connector type is not registered.</returns>
    Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, ConnectorOperationFilter filter, CancellationToken ct);
}
