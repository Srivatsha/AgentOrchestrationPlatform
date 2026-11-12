// File: ITenantRoutingTableProvider.cs
// Backs IModelRoutingPolicy's Step 2 ("Look up the tenant's configured routing table for that
// hint - tenants may pin specific models for cost or compliance reasons") and spec section 9's
// per-tenant routing table. The real provider reads llm.Routes and llm.RouteChainEntries (cached briefly,
// cleared on an admin change) and, for a tenant with no rows at all, falls back to the appsettings
// LlmRouting:* behaviour through ConfigurationTenantRoutingTableProvider. The methods are async because
// the table now lives in the database.

using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Resolves a tenant's configured provider fallback chain for a complexity hint or a logical alias.
/// </summary>
public interface ITenantRoutingTableProvider
{
    /// <summary>
    /// Returns the ordered list of enabled candidates configured for <paramref name="tenantId"/> and
    /// <paramref name="complexityHint"/>, falling back to the tenant's "default" hint route (or, for a
    /// tenant with no routing rows, the platform appsettings chain).
    /// </summary>
    /// <param name="tenantId">The tenant whose routing preferences to look up.</param>
    /// <param name="complexityHint">The calling node's declared complexity hint.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>An ordered list of candidates to try, most-preferred first.</returns>
    /// <exception cref="InvalidOperationException">No chain exists for the hint and there is no default (deny by default).</exception>
    Task<IReadOnlyList<RoutingTableEntry>> GetFallbackChainAsync(Guid tenantId, string complexityHint, CancellationToken ct = default);

    /// <summary>
    /// Resolves a logical model alias (chosen by an agent definition) to an ordered fallback chain.
    /// The alias is only a name: the provider ids and real model ids live in the Gateway's routing table,
    /// never in a workflow or agent definition.
    /// </summary>
    /// <param name="tenantId">The tenant whose alias table to consult.</param>
    /// <param name="modelAlias">The logical alias.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The chain to try, most-preferred first, or <c>null</c> when the alias is unknown (the caller then refuses the call).</returns>
    Task<IReadOnlyList<RoutingTableEntry>?> GetAliasChainAsync(Guid tenantId, string modelAlias, CancellationToken ct = default);
}
