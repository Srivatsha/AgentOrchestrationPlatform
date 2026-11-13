// File: IProviderKeyAdminService.cs
// The admin port for provider keys, used by the Web API Gateway's controllers. Write-only by design: set,
// replace, delete and describe. NO method here returns plaintext, and no overload could, because the
// return types carry only ProviderKeyMetadata. The caller (the controller) decides WHO may call it;
// this service never decides authorisation.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Manages provider keys without ever reading one back.</summary>
public interface IProviderKeyAdminService
{
    /// <summary>True when this deployment can store a key (Vault or a key-encryption key is configured); the Console shows a notice when false.</summary>
    bool IsStorageConfigured { get; }

    /// <summary>Sets or replaces the key of a scope and provider.</summary>
    /// <param name="scope">Tenant default or one project (ids already validated by the caller).</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="apiKey">The plaintext key.</param>
    /// <param name="actorUserId">The authenticated user making the change.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Metadata only.</returns>
    Task<ProviderKeyMetadata> SetAsync(ProviderKeyScope scope, string providerId, string apiKey, Guid actorUserId, CancellationToken ct);

    /// <summary>Deletes the key of a scope and provider.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="actorUserId">The authenticated user making the change.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a key was deleted, false when none existed.</returns>
    Task<bool> DeleteAsync(ProviderKeyScope scope, string providerId, Guid actorUserId, CancellationToken ct);

    /// <summary>Describes one slot.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="providerId">The provider id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Metadata (IsSet false when no key is stored).</returns>
    Task<ProviderKeyMetadata> GetMetadataAsync(ProviderKeyScope scope, string providerId, CancellationToken ct);

    /// <summary>Describes every key-using provider's slot for a scope.</summary>
    /// <param name="scope">Tenant default or one project.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>One metadata entry per provider that uses a key, set or not.</returns>
    Task<IReadOnlyList<ProviderKeyMetadata>> ListAsync(ProviderKeyScope scope, CancellationToken ct);
}
