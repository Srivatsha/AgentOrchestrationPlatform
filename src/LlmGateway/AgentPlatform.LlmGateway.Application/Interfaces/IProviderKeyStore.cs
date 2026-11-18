// File: IProviderKeyStore.cs
// The write side of key storage, implemented in Infrastructure: it encrypts (or sends to Vault) and
// persists the metadata row. Application's IProviderKeyAdminService validates input and calls this; no
// method here returns plaintext.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Stores, deletes and describes provider keys; never returns plaintext.</summary>
public interface IProviderKeyStore
{
    /// <summary>True when a key can be stored here (Vault or a key-encryption key is configured); false means every Save is refused.</summary>
    bool IsStorageConfigured { get; }

    /// <summary>Stores or replaces a key.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="providerId">A validated, key-using provider id.</param>
    /// <param name="apiKey">The validated plaintext key (held only for this call).</param>
    /// <param name="actorUserId">The user making the change.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The resulting metadata.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.ProviderKeyStorageNotConfiguredException">Neither Vault nor a key-encryption key is configured.</exception>
    Task<ProviderKeyMetadata> SaveAsync(ProviderKeyScope scope, string providerId, string apiKey, Guid actorUserId, CancellationToken ct);

    /// <summary>Deletes a key (and its Vault secret, when the row says Vault).</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a key existed and was removed.</returns>
    Task<bool> DeleteAsync(ProviderKeyScope scope, string providerId, CancellationToken ct);

    /// <summary>Describes one slot.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The metadata, or null when nothing is stored.</returns>
    Task<ProviderKeyMetadata?> GetMetadataAsync(ProviderKeyScope scope, string providerId, CancellationToken ct);

    /// <summary>Lists the stored slots of one scope.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Metadata for each stored key.</returns>
    Task<IReadOnlyList<ProviderKeyMetadata>> ListAsync(ProviderKeyScope scope, CancellationToken ct);
}
