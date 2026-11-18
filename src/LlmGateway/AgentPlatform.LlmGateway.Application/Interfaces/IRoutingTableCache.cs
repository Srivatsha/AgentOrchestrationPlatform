// File: IRoutingTableCache.cs
// The invalidation hook of the tenant routing table cache (kept at most 30 seconds per tenant). The
// routing admin service calls it after a change so this process uses the new chain on the next call.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Clears cached routing tables.</summary>
public interface IRoutingTableCache
{
    /// <summary>Drops the cached routing table of one tenant in this process.</summary>
    /// <param name="tenantId">The tenant whose table changed.</param>
    void Invalidate(Guid tenantId);
}
