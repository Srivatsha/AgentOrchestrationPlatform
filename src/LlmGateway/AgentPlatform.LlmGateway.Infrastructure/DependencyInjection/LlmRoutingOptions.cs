// File: LlmRoutingOptions.cs
// Binds to the "LlmRouting" configuration section: the platform-wide default fallback chain per
// complexity hint, plus per-tenant overrides. See
// ExternalServices/ConfigurationTenantRoutingTableProvider.cs for how this is consumed, and
// Application/Interfaces/ITenantRoutingTableProvider.cs's header for why this is configuration
// rather than a database table (no schema exists for it in data-model-specification.md).

namespace AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;

/// <summary>One (provider, model) pair as it appears in configuration.</summary>
/// <param name="ProviderId">The provider id to try.</param>
/// <param name="ModelId">The model identifier to request from that provider.</param>
public sealed record RoutingCandidateOptions(string ProviderId, string ModelId);

/// <summary>
/// The platform-wide default fallback chain, per complexity hint, plus any per-tenant overrides.
/// </summary>
public sealed class LlmRoutingOptions
{
    /// <summary>The configuration section name this type binds to.</summary>
    public const string SectionName = "LlmRouting";

    /// <summary>
    /// The default fallback chain used when a tenant has no override for a given complexity hint,
    /// keyed by complexity hint (e.g. "classification", "deep-reasoning"). Each value is an
    /// ordered list of candidates, most-preferred first.
    /// </summary>
    public Dictionary<string, List<RoutingCandidateOptions>> DefaultChainsByComplexityHint { get; init; } = new();

    /// <summary>
    /// Per-tenant overrides. Outer key is the tenant's GUID as a string (configuration keys are
    /// always strings); inner dictionary has the same shape as <see cref="DefaultChainsByComplexityHint"/>.
    /// A tenant listed here only for some complexity hints still falls back to the platform default
    /// for any hint it doesn't override.
    /// </summary>
    public Dictionary<string, Dictionary<string, List<RoutingCandidateOptions>>> TenantOverrides { get; init; } = new();

    /// <summary>Platform-wide logical model aliases (as an agent definition names them) mapped to ordered fallback chains.</summary>
    public Dictionary<string, List<RoutingCandidateOptions>> ModelAliases { get; init; } = new();

    /// <summary>Per-tenant alias tables, keyed by tenant id then alias; consulted before <see cref="ModelAliases"/>.</summary>
    public Dictionary<string, Dictionary<string, List<RoutingCandidateOptions>>> TenantModelAliases { get; init; } = new();
}
