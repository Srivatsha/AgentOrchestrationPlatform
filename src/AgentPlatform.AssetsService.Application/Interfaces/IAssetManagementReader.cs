// File: IAssetManagementReader.cs
// Added 2026-10-29 (Tier 5): a listing capability §17 never specified - IAssetReader is a
// lookup-by-name port for workflow nodes, not a management-UI listing port. Additive; does not
// change IAssetReader/IAssetWriter's existing, already-Approved contracts.

namespace AgentPlatform.AssetsService.Application.Interfaces;

using AgentPlatform.AssetsService.Application.Models;

/// <summary>Lists assets for the Console's Assets module. Read-only, not gated behind
/// assets.manage - same "reads are open, writes are gated" asymmetry already established for
/// Projects/Queues.</summary>
public interface IAssetManagementReader
{
    /// <summary>Lists assets visible to the ambient tenant, newest-updated first. Added
    /// 2026-10-30 (flat project scoping): with <paramref name="projectId"/> given, narrowed to
    /// that project's own rows only (the console's per-project Assets tab); with it null,
    /// unfiltered - tenant-level defaults and every project-level override, exactly the prior
    /// behavior.</summary>
    /// <param name="projectId">Optional project filter.</param>
    Task<IReadOnlyList<AssetSummary>> ListAssetsAsync(Guid? projectId = null);

    /// <summary>Lists ONE page of assets (build-console-pagination): the project filter and the caller's project-access
    /// filter are applied inside the query, then the count and the OFFSET/FETCH page are taken over the same rows,
    /// newest-updated first (name as the tiebreaker).</summary>
    /// <param name="projectId">Optional project filter.</param>
    /// <param name="sharedOnly">True to list only tenant-wide assets (no project), the Console's Shared view; ignored when a project filter is given.</param>
    /// <param name="accessibleProjectIds">The projects the caller may reach; null means unrestricted (tenant Admin). An asset
    /// with no project is always visible.</param>
    /// <param name="page">The 1-based page (already normalised).</param>
    /// <param name="pageSize">Rows per page (already normalised to 1..100).</param>
    /// <returns>The page and the total matching the same filters.</returns>
    Task<AssetSummaryPage> ListAssetsPageAsync(Guid? projectId, bool sharedOnly, IReadOnlyCollection<Guid>? accessibleProjectIds, int page, int pageSize);
}
