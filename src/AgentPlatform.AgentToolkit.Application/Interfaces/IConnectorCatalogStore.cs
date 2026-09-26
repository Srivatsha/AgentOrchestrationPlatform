// File: IConnectorCatalogStore.cs
// The persistence port behind connectors.ConnectorRegistry/ConnectorCapabilities
// (data-model-specification.md §4.7/§8.7) - what Studio's node palette ultimately reads. Kept
// separate from IConnectorRegistry (the in-process runtime resolver) per the ISP split already
// documented on that file.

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
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="definition"/> is null.</exception>
    Task UpsertAsync(ConnectorDefinition definition, CancellationToken ct);

    /// <summary>Reads every connector currently registered in the catalog, with their declared capabilities.</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>Every registered <see cref="ConnectorDefinition"/>.</returns>
    Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct);

    /// <summary>Reads one connector's catalog entry by its type key, if registered.</summary>
    /// <param name="connectorType">The connector type key to look up.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The matching <see cref="ConnectorDefinition"/>, or <c>null</c> if not registered.</returns>
    Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct);
}
