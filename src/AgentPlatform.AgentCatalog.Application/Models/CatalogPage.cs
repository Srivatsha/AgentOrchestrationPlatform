// File: CatalogPage.cs
// One page of catalog list rows (agents or tools) plus the total across all pages, returned by the catalog readers and
// stores that page inside the database query (build-console-pagination). Plain DTO, no behavior.

namespace AgentPlatform.AgentCatalog.Application.Models;

/// <summary>One page of a catalog list and the total number of rows matching the same filter.</summary>
/// <typeparam name="T">The summary type (<c>AgentSummary</c> or <c>ToolSummary</c>).</typeparam>
/// <param name="Items">The rows of the requested page, ordered by name.</param>
/// <param name="TotalCount">How many rows match across all pages.</param>
public sealed record CatalogPage<T>(IReadOnlyList<T> Items, int TotalCount);
