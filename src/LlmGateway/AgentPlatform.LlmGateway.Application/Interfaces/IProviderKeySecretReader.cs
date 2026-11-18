// File: IProviderKeySecretReader.cs
// The persistence-side plaintext read, implemented in Infrastructure (Vault read, or AES-GCM decrypt of the
// stored row). Used by the key resolver only. It replaces the old platform-wide IProviderKeySecretStore
// (GetApiKeyAsync(providerId)), which had no tenant or project scope and has left the call path.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Reads the plaintext key of one exact scope.</summary>
public interface IProviderKeySecretReader
{
    /// <summary>Reads the key stored for exactly this scope (no fallback between scopes).</summary>
    /// <param name="scope">Tenant default (ProjectId null) or one project.</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The credential, or null when no key is stored in that scope.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.ProviderKeyDecryptionException">The stored ciphertext does not belong to this scope or the key-encryption key is wrong.</exception>
    Task<ProviderCredential?> ReadAsync(ProviderKeyScope scope, string providerId, CancellationToken ct);
}
