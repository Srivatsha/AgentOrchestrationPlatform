// File: RunAssetSnapshot.cs
// build-asset-secrets: what a run's engine history recorded about the assets the run bound. The Agent
// Runner looks the assets up once at run start (ResolveAssetsActivity) and the engine records the result;
// this is that record, read back. A run from before the secret flag existed has no IsSecret field in it,
// and a run that binds no assets has no such activity at all.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>How the recorded asset lookup came out when the history was read.</summary>
public enum AssetSnapshotStatus
{
    /// <summary>The run recorded no asset lookup (it binds no assets, or predates the feature, or the lookup never completed).</summary>
    None,

    /// <summary>The lookup result was read.</summary>
    Read,

    /// <summary>A lookup result is recorded but could not be understood. The caller must fail closed.</summary>
    Unreadable,
}

/// <summary>One looked-up asset as recorded.</summary>
/// <param name="Name">The asset name as the workflow bound it.</param>
/// <param name="ValueJson">The value as raw JSON (a Text value is a JSON string literal); null for a missing or credential asset.</param>
/// <param name="IsSecret">True when the run recorded the asset as secret; false for an old record with no such field.</param>
public sealed record AssetSnapshotEntry(string Name, string? ValueJson, bool IsSecret);

/// <summary>The asset lookup a run recorded.</summary>
/// <param name="Status">Whether a lookup was recorded and readable.</param>
/// <param name="Entries">The assets, in recorded order; empty unless <paramref name="Status"/> is Read.</param>
public sealed record RunAssetSnapshot(AssetSnapshotStatus Status, IReadOnlyList<AssetSnapshotEntry> Entries)
{
    /// <summary>No lookup recorded.</summary>
    public static RunAssetSnapshot None { get; } = new(AssetSnapshotStatus.None, Array.Empty<AssetSnapshotEntry>());

    /// <summary>A recorded lookup that could not be read.</summary>
    public static RunAssetSnapshot Unreadable { get; } = new(AssetSnapshotStatus.Unreadable, Array.Empty<AssetSnapshotEntry>());
}

/// <summary>What a history says about its own instance and whether it started sub-workflows. Which instances are the children comes from the engine's Instances table, not from here.</summary>
/// <param name="InstanceId">The engine instance id of the run the history belongs to (from its ExecutionStarted event), or null when the history does not record it.</param>
/// <param name="HasChildren">True when the history holds at least one SubOrchestrationInstanceCreated event. The real engine records that event with an empty InstanceId, so the id is deliberately not read.</param>
public sealed record RunChildLinks(string? InstanceId, bool HasChildren)
{
    /// <summary>No instance id and no children.</summary>
    public static RunChildLinks None { get; } = new(null, false);
}
