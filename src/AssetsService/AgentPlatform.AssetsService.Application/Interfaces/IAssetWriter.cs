// File: IAssetWriter.cs
// The literal public contract from component-technical-specification.md §17's "Core contracts"
// block, reproduced signature-for-signature. Console's assets module only - ISP: a component
// reading Credential-type assets via IAssetReader.GetCredentialAsync never needs to see this
// interface. Every mutation here is gated on "assets.manage" via IPermissionChecker (§18) -
// enforced by the concrete AssetWriterService, not by this interface itself (an interface cannot
// enforce authorization; see that file's header).

namespace AgentPlatform.AssetsService.Application.Interfaces;

using System.Text.Json;

/// <summary>Asset management — Console's assets module only.</summary>
public interface IAssetWriter
{
    /// <summary>Upserts a <c>Text</c>-typed asset.</summary>
    Task UpsertTextAsync(string name, Guid? projectId, string value);

    /// <summary>Upserts a <c>Text</c>-typed asset with the secret option (build-asset-secrets).
    /// <paramref name="value"/> null means "keep the stored value" and is allowed only when the asset is
    /// already secret and stays secret; turning the flag off needs a new value
    /// (<c>AssetInvalidInputException</c>). <paramref name="isSecret"/> null keeps the asset's current flag; only an explicit false
    /// turns it off. A secret value must be at least 8 characters. A secret value is write-only: no read ever returns it.</summary>
    Task UpsertTextAsync(string name, Guid? projectId, string? value, bool? isSecret);

    /// <summary>Upserts an <c>Integer</c>-typed asset.</summary>
    Task UpsertIntegerAsync(string name, Guid? projectId, long value);

    /// <summary>Upserts a <c>Bool</c>-typed asset.</summary>
    Task UpsertBoolAsync(string name, Guid? projectId, bool value);

    /// <summary>Upserts a <c>Json</c>-typed asset.</summary>
    Task UpsertJsonAsync(string name, Guid? projectId, JsonDocument value);

    /// <remarks>Stores only the (TargetType, ScopeName) pair — the secret
    /// itself is never passed through this service. No catalog check is
    /// performed here (none exists to check against; see the Responsibility
    /// section's 2026-10-02 correction) — an unauthorized pointer simply
    /// Denies, fail-closed, the first time GetCredentialAsync is actually
    /// called for a real run.</remarks>
    Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName);

    /// <summary>Upserts a <c>Credential</c> pointer with its kind (build-project-connections D5). <paramref name="credentialKind"/> null keeps the stored kind (a new asset has none);
    /// an empty or "NotStated" value clears it; <c>UsernamePassword</c>, <c>Microsoft365App</c> and <c>ApiCredential</c> set it; anything else is <c>AssetInvalidInputException</c>.
    /// Changing the pair or kind of, or replacing, an asset a live project link uses is <c>CredentialAssetLinkedException</c> (D7).</summary>
    Task UpsertCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName, string? credentialKind);

    /// <summary>Deletes an asset (of any type) by name and scope.</summary>
    Task DeleteAsync(string name, Guid? projectId);
}
