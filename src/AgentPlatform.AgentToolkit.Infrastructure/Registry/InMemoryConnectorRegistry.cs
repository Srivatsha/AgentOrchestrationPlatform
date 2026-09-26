// File: InMemoryConnectorRegistry.cs
// The in-process IConnectorRegistry implementation - a thin wrapper over DI's own IServiceProvider
// keyed factory support, since .NET 8's Microsoft.Extensions.DependencyInjection does not ship
// string-keyed service resolution in the version pinned across this solution. A dictionary of
// factories, populated once at startup by AddAgentToolkit, is the simplest correct mechanism:
// each factory invocation returns a brand-new IToolConnector instance (see IConnectorRegistry's
// own doc comment for why a shared singleton instance would be wrong here).

using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Infrastructure.Registry;

/// <summary>DI-backed <see cref="IConnectorRegistry"/>: a fixed map of connector type to a factory that creates a fresh instance per call.</summary>
public sealed class InMemoryConnectorRegistry : IConnectorRegistry
{
    private readonly IReadOnlyDictionary<string, Func<IToolConnector>> _factories;

    /// <summary>Constructs the registry with its fixed set of connector factories.</summary>
    /// <param name="factories">Maps a connector type key to a factory producing a fresh <see cref="IToolConnector"/> instance.</param>
    public InMemoryConnectorRegistry(IReadOnlyDictionary<string, Func<IToolConnector>> factories)
    {
        _factories = factories;
    }

    /// <summary>Creates a new, not-yet-connected connector instance for the given connector type.</summary>
    /// <param name="connectorType">The connector type key to resolve.</param>
    /// <returns>A fresh <see cref="IToolConnector"/> instance.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no factory is registered under <paramref name="connectorType"/>.</exception>
    public IToolConnector CreateConnector(string connectorType)
    {
        if (!_factories.TryGetValue(connectorType, out var factory))
        {
            throw new KeyNotFoundException($"No connector is registered for type '{connectorType}'. Registered types: {string.Join(", ", _factories.Keys)}.");
        }

        return factory();
    }

    /// <summary>Lists every connector type this process has a registration for.</summary>
    /// <returns>The distinct set of registered connector type keys.</returns>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => _factories.Keys.ToArray();
}
