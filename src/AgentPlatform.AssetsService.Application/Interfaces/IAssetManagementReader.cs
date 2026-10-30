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
    /// <summary>Lists every asset visible to the ambient tenant (tenant-level defaults and every
    /// project-level override), newest-updated first.</summary>
    Task<IReadOnlyList<AssetSummary>> ListAssetsAsync();
}
