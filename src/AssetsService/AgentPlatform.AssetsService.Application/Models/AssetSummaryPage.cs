// File: AssetSummaryPage.cs
// One page of AssetSummary rows plus the total across all pages, returned by
// IAssetManagementReader.ListAssetsPageAsync (build-console-pagination). The page is cut inside the database query,
// after the project-access filter, so TotalCount never counts an asset the caller cannot see. Plain DTO, no behavior.

namespace AgentPlatform.AssetsService.Application.Models;

/// <summary>A page of <see cref="AssetSummary"/> rows with the total matching count.</summary>
/// <param name="Items">The assets of the requested page, newest-updated first.</param>
/// <param name="TotalCount">How many assets match the filters across all pages.</param>
public sealed record AssetSummaryPage(IReadOnlyList<AssetSummary> Items, int TotalCount);
