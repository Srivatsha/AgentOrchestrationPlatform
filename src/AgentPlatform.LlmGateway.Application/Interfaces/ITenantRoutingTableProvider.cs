// File: ITenantRoutingTableProvider.cs
// Backs IModelRoutingPolicy's Step 2 ("Look up the tenant's configured routing table for that
// hint - tenants may pin specific models for cost or compliance reasons") and this chunk's own
// Deliverable ("per-tenant routing table"). There is no dedicated table in
// data-model-specification.md for per-tenant LLM routing preferences (unlike, say,
// tenancy.TenantQuotas) - this is implemented as configuration (see
// Infrastructure/DependencyInjection/LlmRoutingOptions and
// Infrastructure/ExternalServices/ConfigurationTenantRoutingTableProvider), behind this port so a
// future schema-backed implementation could replace it without touching IModelRoutingPolicy or
// LlmGatewayService.

using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Resolves a tenant's configured provider fallback chain for a given complexity hint.
/// </summary>
public interface ITenantRoutingTableProvider
{
    /// <summary>
    /// Returns the ordered list of (ProviderId, ModelId) candidates configured for
    /// <paramref name="tenantId"/> and <paramref name="complexityHint"/>, falling back to the
    /// platform-wide default chain when the tenant has no override.
    /// </summary>
    /// <param name="tenantId">The tenant whose routing preferences to look up.</param>
    /// <param name="complexityHint">The calling node's declared complexity hint.</param>
    /// <returns>An ordered, non-empty list of candidates to try, most-preferred first.</returns>
    IReadOnlyList<RoutingTableEntry> GetFallbackChain(Guid tenantId, string complexityHint);
}
