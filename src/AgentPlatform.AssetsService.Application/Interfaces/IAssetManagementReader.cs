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
}
