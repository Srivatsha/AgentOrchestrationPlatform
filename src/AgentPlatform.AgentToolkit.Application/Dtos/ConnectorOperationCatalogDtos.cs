// File: ConnectorOperationCatalogDtos.cs
// Read models for the connector operations catalog: a connector with its operation counts and platform
// features, and the filter a caller may apply to a connector's operations.

using AgentPlatform.AgentToolkit.Domain.Enums;

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>One connector in the catalog with how many operations it offers and its platform features.</summary>
/// <param name="ConnectorType">The connector type key.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="Version">The connector's version.</param>
/// <param name="PlatformFeatures">The coarse platform capabilities it declares (connectors.ConnectorCapabilities), as text.</param>
/// <param name="TotalOperations">All operations.</param>
/// <param name="AvailableOperations">Operations with a runtime.</param>
/// <param name="PlannedOperations">Operations described only.</param>
public sealed record ConnectorCatalogSummary(
    string ConnectorType,
    string DisplayName,
    string Version,
    IReadOnlyList<string> PlatformFeatures,
    int TotalOperations,
    int AvailableOperations,
    int PlannedOperations);

/// <summary>Filter for a connector's operations; every member is optional and they combine with AND.</summary>
/// <param name="Category">Exact category (case-insensitive), or null.</param>
/// <param name="Status">Available or Planned, or null.</param>
/// <param name="Search">Text matched against key, name, category and description (case-insensitive substring), or null.</param>
public sealed record ConnectorOperationFilter(string? Category, ConnectorOperationStatus? Status, string? Search);
