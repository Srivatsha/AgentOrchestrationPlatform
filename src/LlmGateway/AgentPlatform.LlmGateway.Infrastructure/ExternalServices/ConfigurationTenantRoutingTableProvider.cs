// File: ConfigurationTenantRoutingTableProvider.cs
// The appsettings-backed ITenantRoutingTableProvider, reading LlmRoutingOptions (LlmRouting:*). Since
// build-llm-provider-settings the tenant routing table lives in llm.Routes; this class is now the FALLBACK
// that DatabaseTenantRoutingTableProvider delegates to for a tenant that has no routing rows at all, so a
// deployment that never configured the table behaves exactly as before.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

using Microsoft.Extensions.Options;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Resolves a tenant's fallback chain from bound configuration, falling back to the
/// platform-wide default chain only for a tenant with no override table declared at all.
/// </summary>
public sealed class ConfigurationTenantRoutingTableProvider : ITenantRoutingTableProvider
{
    private readonly LlmRoutingOptions _options;

    /// <summary>Creates the provider over bound <see cref="LlmRoutingOptions"/>.</summary>
    /// <param name="options">The configured default and per-tenant routing chains.</param>
    public ConfigurationTenantRoutingTableProvider(IOptions<LlmRoutingOptions> options)
    {
        _options = options.Value;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the tenant's override dictionary by its GUID string form.
    /// 2. If the tenant has an override table AND it contains this exact complexity hint, use it.
    /// 3. If the tenant has an override table but this hint is NOT in it, this is a deny, not a
    ///    fall-through (SECURITY REVIEW FIX, hardening finding H4): a tenant who declared their own
    ///    routing table did so for cost/compliance/data-residency reasons per
    ///    component-technical-specification.md §9 Step 2, and ComplexityHint is an unvalidated,
    ///    caller-supplied string (see LlmRequest.ComplexityHint's own doc) - silently falling
    ///    through to the platform-wide default chain for a hint the tenant never configured could
    ///    route that tenant's data to a provider they never approved. Deny-by-default wins here.
    /// 4. Only a tenant with NO override table at all (never configured one) falls through to the
    ///    platform-wide default chain for this hint, then to the "default" catch-all chain if even
    ///    that is missing - a configuration error, not a per-request condition.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a tenant WITH a declared override table has no entry for this complexity hint
    /// (deny-by-default), or when a tenant with no override table has no matching platform default
    /// and no "default" catch-all chain either (a configuration error).
    /// </exception>
    public Task<IReadOnlyList<RoutingTableEntry>> GetFallbackChainAsync(Guid tenantId, string complexityHint, CancellationToken ct = default) =>
        Task.FromResult(GetFallbackChain(tenantId, complexityHint));

    /// <summary>Synchronous lookup of the appsettings chain for a hint (the logic the async method wraps).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="complexityHint">The hint.</param>
    /// <returns>The configured chain.</returns>
    /// <exception cref="InvalidOperationException">Denied: a tenant override with no entry, or no entry and no default.</exception>
    private IReadOnlyList<RoutingTableEntry> GetFallbackChain(Guid tenantId, string complexityHint)
    {
        var tenantKey = tenantId.ToString();

        if (_options.TenantOverrides.TryGetValue(tenantKey, out var tenantChains))
        {
            if (tenantChains.TryGetValue(complexityHint, out var tenantChain))
            {
                return Map(tenantChain);
            }

            throw new InvalidOperationException(
                $"Tenant {tenantId} has a declared LlmRouting override table but no entry for complexity hint '{complexityHint}' - denying rather than silently falling through to the platform default chain.");
        }

        if (_options.DefaultChainsByComplexityHint.TryGetValue(complexityHint, out var defaultChain))
        {
            return Map(defaultChain);
        }

        if (_options.DefaultChainsByComplexityHint.TryGetValue("default", out var catchAllChain))
        {
            return Map(catchAllChain);
        }

        throw new InvalidOperationException(
            $"No LlmRouting configuration entry exists for complexity hint '{complexityHint}' and no 'default' catch-all chain is configured.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look in the tenant's own alias table first.
    /// 2. Fall back to the platform-wide alias table.
    /// 3. Return null when neither names the alias, so the routing policy refuses the call.
    /// </remarks>
    public Task<IReadOnlyList<RoutingTableEntry>?> GetAliasChainAsync(Guid tenantId, string modelAlias, CancellationToken ct = default) =>
        Task.FromResult(GetAliasChain(tenantId, modelAlias));

    /// <summary>Synchronous alias lookup in the appsettings tables (the logic the async method wraps).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="modelAlias">The alias.</param>
    /// <returns>The chain, or null when unknown.</returns>
    private IReadOnlyList<RoutingTableEntry>? GetAliasChain(Guid tenantId, string modelAlias)
    {
        if (_options.TenantModelAliases.TryGetValue(tenantId.ToString(), out var tenantAliases)
            && tenantAliases.TryGetValue(modelAlias, out var tenantChain))
        {
            return Map(tenantChain);
        }

        return _options.ModelAliases.TryGetValue(modelAlias, out var chain) ? Map(chain) : null;
    }

    /// <summary>Maps bound configuration candidates onto the Application-level <see cref="RoutingTableEntry"/> shape.</summary>
    /// <param name="candidates">The configured candidates, in order.</param>
    /// <returns>The same candidates as <see cref="RoutingTableEntry"/> values.</returns>
    private static IReadOnlyList<RoutingTableEntry> Map(List<RoutingCandidateOptions> candidates) =>
        candidates.Select(c => new RoutingTableEntry(c.ProviderId, c.ModelId)).ToList();
}
