// File: IProviderKeyResolver.cs
// The resolver port used ONLY by the LLM call path (the routing policy). It is the one place plaintext
// leaves the key store, and it is separate from the admin port on purpose: nothing that serves an HTTP
// request for key management can reach plaintext through it.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Resolves the provider API key to use for one call.</summary>
public interface IProviderKeyResolver
{
    /// <summary>Resolves the key for a (tenant, project, provider).</summary>
    /// <param name="tenantId">The tenant, taken from the validated request context.</param>
    /// <param name="projectId">The project the platform derived for this call, or null when the call has none.</param>
    /// <param name="providerId">The provider about to be called.</param>
    /// <param name="requireProjectKeys">The tenant's "require project keys" switch exactly as the routing policy already read it for this call; the resolver never reads it again, so one call cannot see two different values.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The credential and the scope that supplied it.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.ProviderKeyMissingException">No usable key exists.</exception>
    Task<ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, bool requireProjectKeys, CancellationToken ct);
}
