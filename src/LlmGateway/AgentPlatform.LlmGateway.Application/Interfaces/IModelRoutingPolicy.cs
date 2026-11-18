// File: IModelRoutingPolicy.cs
// Exact contract and Steps from component-technical-specification.md §9's Core contracts block.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Decides which provider/model handles a given call.</summary>
public interface IModelRoutingPolicy
{
    /// <summary>
    /// Resolves the provider client and model identifier to use for <paramref name="request"/>.
    /// </summary>
    /// <param name="request">The request whose complexity hint and tenant drive routing.</param>
    /// <returns>The resolved <see cref="ResolvedRoute"/>.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.NoAvailableLlmProviderException">
    /// Thrown when every provider in the resolved tenant's fallback chain is currently circuit-broken.
    /// </exception>
    /// <remarks>
    /// Steps:
    /// 1. Read the calling node's declared complexity hint (e.g.
    ///    "classification" vs "deep-reasoning") from LlmRequest.Metadata.
    /// 2. Look up the tenant's configured routing table for that hint -
    ///    tenants may pin specific models for cost or compliance reasons.
    /// 3. If the preferred provider is circuit-broken (see reliability
    ///    notes), fall back to the next configured provider in order.
    /// 4. Return the resolved ILlmProviderClient plus the resolved model
    ///    identifier to use.
    /// </remarks>
    Task<ResolvedRoute> ResolveAsync(LlmRequest request);
}
