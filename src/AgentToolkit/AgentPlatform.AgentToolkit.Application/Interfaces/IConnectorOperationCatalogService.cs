// File: IConnectorOperationCatalogService.cs
// The Application port the Platform API's connector catalog endpoints call. It validates the raw
// query-string filters and delegates the reads to IConnectorCatalogStore; no controller holds that logic.

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Domain.Entities;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>Reads the connector operations catalog for the Agent Hub and the tool editor.</summary>
public interface IConnectorOperationCatalogService
{
    /// <summary>Lists every connector with operation counts and platform features.</summary>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>One summary per registered connector, ordered by display name.</returns>
    Task<IReadOnlyList<ConnectorCatalogSummary>> ListConnectorsAsync(CancellationToken ct);

    /// <summary>Gets one connector's summary (engine, source, counts, platform features).</summary>
    /// <param name="connectorType">The connector type key.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The summary, or null when the connector type is unknown.</returns>
    Task<ConnectorCatalogSummary?> GetConnectorAsync(string connectorType, CancellationToken ct);

    /// <summary>Lists one connector's operations, filtered.</summary>
    /// <param name="connectorType">The connector type key.</param>
    /// <param name="category">Optional category filter.</param>
    /// <param name="status">Optional status text ("Available" or "Planned", case-insensitive).</param>
    /// <param name="search">Optional search text.</param>
    /// <param name="ct">Cancellation for the database round-trip.</param>
    /// <returns>The operations, or null when the connector type is unknown.</returns>
    /// <exception cref="ArgumentException">When <paramref name="status"/> is not Available or Planned, or <paramref name="search"/> is too long.</exception>
    Task<IReadOnlyList<ConnectorOperation>?> ListOperationsAsync(string connectorType, string? category, string? status, string? search, CancellationToken ct);
}
