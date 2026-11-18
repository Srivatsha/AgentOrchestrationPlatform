// File: ProviderKeyMetadata.cs
// The only thing the admin side can ever learn about a stored provider key: that it is set, its last four
// characters, when and by whom it changed, and how it is stored. There is no field that could carry the
// key, and no admin method returns anything else.

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>Display-safe facts about one provider key slot.</summary>
/// <param name="ProviderId">The provider the slot is for.</param>
/// <param name="IsSet">Whether a key is stored.</param>
/// <param name="Last4">The final four characters, or null when not set.</param>
/// <param name="UpdatedAt">When the key was last set or replaced (UTC), or null when not set.</param>
/// <param name="UpdatedByUserId">Who last changed it, or null when not set.</param>
/// <param name="StorageKind">"Vault" or "Encrypted", or null when not set.</param>
/// <param name="ProviderKeyId">The opaque key id (the cost ledger's ProviderKeyRef), or null when not set.</param>
public sealed record ProviderKeyMetadata(
    string ProviderId,
    bool IsSet,
    string? Last4,
    DateTime? UpdatedAt,
    Guid? UpdatedByUserId,
    string? StorageKind,
    Guid? ProviderKeyId)
{
    /// <summary>Builds the "not set" metadata for a provider.</summary>
    /// <param name="providerId">The provider id.</param>
    /// <returns>Metadata with IsSet false and every other field null.</returns>
    public static ProviderKeyMetadata NotSet(string providerId) => new(providerId, false, null, null, null, null, null);
}
