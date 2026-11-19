// File: RelationalProviderRegistry.cs
// The in-process registry of relational providers (threat model C7). "Registered in this process" means an IRelationalProvider that is registered in the
// service provider AND reports IsOperational; a registered stub (the SqlServer adapter before the Data Dev fills it) is therefore NOT registered for the
// purposes of the connector catalog, the manifest parser and the runtime, so a catalog row can never say Available for an engine that cannot run.

namespace AgentPlatform.RelationalEngine.Application.Provider;

/// <summary>Finds the operational relational providers of this process.</summary>
public interface IRelationalProviderRegistry
{
    /// <summary>Names of the providers that are registered and operational.</summary>
    IReadOnlySet<string> OperationalProviderNames { get; }

    /// <summary>Finds an operational provider by name (ordinal).</summary>
    /// <param name="providerName">The provider name from the manifest.</param>
    /// <returns>The provider, or null when none is registered and operational under that name.</returns>
    IRelationalProvider? Find(string providerName);
}

/// <summary>The registry over the providers the container holds.</summary>
public sealed class RelationalProviderRegistry : IRelationalProviderRegistry
{
    private readonly Dictionary<string, IRelationalProvider> _providers;

    /// <summary>Creates the registry.</summary>
    /// <param name="providers">Every registered provider; non-operational ones are ignored.</param>
    public RelationalProviderRegistry(IEnumerable<IRelationalProvider> providers)
    {
        _providers = providers.Where(p => p.IsOperational).GroupBy(p => p.ProviderName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public IReadOnlySet<string> OperationalProviderNames => _providers.Keys.ToHashSet(StringComparer.Ordinal);

    /// <inheritdoc/>
    public IRelationalProvider? Find(string providerName) => _providers.TryGetValue(providerName, out var provider) ? provider : null;
}
