// File: AssetSummary.cs
// Added 2026-10-29 (Tier 5, build-console-orchestrator-modules): §17 specified typed getters by
// name (IAssetReader) but never a way to list all assets for a management UI - a real gap, not
// a deliberate omission. Credential-type rows expose only their scope pair here, NEVER a value -
// this type has no field capable of carrying a secret, matching assets.Assets' own table shape.

namespace AgentPlatform.AssetsService.Application.Models;

/// <summary>One <c>assets.Assets</c> row, as returned by <c>IAssetManagementReader.ListAssetsAsync</c>.
/// <see cref="ValuePreview"/> is populated for every non-Credential type (the asset's actual value,
/// stringified for display) and is <see langword="null"/> for Credential - callers must never infer
/// a Credential asset's secret from this type, because it has no field that could hold one.</summary>
/// <param name="Name">The asset's name.</param>
/// <param name="ProjectId">The owning project, or <see langword="null"/> for a tenant-level default.</param>
/// <param name="AssetTypeName">The asset's type, as a readable name (Text/Integer/Bool/Json/Credential).</param>
/// <param name="ValuePreview">The stringified value for Text/Integer/Bool/Json; always null for Credential.</param>
/// <param name="CredentialTargetType">Populated only for Credential; the Broker's TargetType.</param>
/// <param name="CredentialScopeName">Populated only for Credential; the Broker's ScopeName.</param>
/// <param name="UpdatedAt">When this asset was last written.</param>
public sealed record AssetSummary(
    string Name,
    Guid? ProjectId,
    string AssetTypeName,
    string? ValuePreview,
    string? CredentialTargetType,
    string? CredentialScopeName,
    DateTimeOffset UpdatedAt);
