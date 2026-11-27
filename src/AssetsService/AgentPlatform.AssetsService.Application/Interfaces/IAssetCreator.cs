// File: IAssetCreator.cs
// Added 2026-11-07 (build-console-module-fixes, G11). Additive companion to IAssetWriter (whose
// signatures are unchanged): create-only variants that refuse to replace an existing asset. The
// upsert methods stay for Edit. Same assets.manage gate and project validation as IAssetWriter.

namespace AgentPlatform.AssetsService.Application.Interfaces;

using System.Text.Json;

/// <summary>Create-only asset writes: each throws <c>AssetAlreadyExistsException</c> if the name is taken at that scope.</summary>
public interface IAssetCreator
{
    /// <summary>Creates a <c>Text</c> asset.</summary>
    Task CreateTextAsync(string name, Guid? projectId, string value);

    /// <summary>Creates a <c>Text</c> asset with the secret option (build-asset-secrets). A secret asset needs a value at creation,
    /// and that value must be at least 8 characters (<c>AssetInvalidInputException</c>). A null flag means not secret.</summary>
    Task CreateTextAsync(string name, Guid? projectId, string? value, bool? isSecret);

    /// <summary>Creates an <c>Integer</c> asset.</summary>
    Task CreateIntegerAsync(string name, Guid? projectId, long value);

    /// <summary>Creates a <c>Bool</c> asset.</summary>
    Task CreateBoolAsync(string name, Guid? projectId, bool value);

    /// <summary>Creates a <c>Json</c> asset.</summary>
    Task CreateJsonAsync(string name, Guid? projectId, JsonDocument value);

    /// <summary>Creates a <c>Credential</c> pointer asset (target type and scope name only, never a secret).</summary>
    Task CreateCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName);

    /// <summary>Creates a <c>Credential</c> pointer asset with its kind (build-project-connections D5): <c>UsernamePassword</c>, <c>Microsoft365App</c>, <c>ApiCredential</c>,
    /// or null / blank for "not stated". Any other text is <c>AssetInvalidInputException</c>. Never a secret.</summary>
    Task CreateCredentialPointerAsync(string name, Guid? projectId, string targetType, string scopeName, string? credentialKind);
}
