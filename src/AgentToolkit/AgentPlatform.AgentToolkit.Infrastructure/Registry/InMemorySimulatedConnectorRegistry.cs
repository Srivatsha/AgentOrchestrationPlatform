// File: InMemorySimulatedConnectorRegistry.cs
// The ISimulatedConnectorRegistry implementation - a thin wrapper composing InMemoryConnectorRegistry
// rather than duplicating its factory-lookup logic, since DI registers this against a completely
// separate factory map (simulated connectors only) but the resolution mechanics are identical.

using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Infrastructure.Registry;

/// <summary>DI-backed <see cref="ISimulatedConnectorRegistry"/>, composing <see cref="InMemoryConnectorRegistry"/> over a factory map of simulated connector implementations.</summary>
public sealed class InMemorySimulatedConnectorRegistry : ISimulatedConnectorRegistry
{
    private readonly InMemoryConnectorRegistry _inner;

    /// <summary>Constructs the registry with its fixed set of simulated-connector factories.</summary>
    /// <param name="factories">Maps a connector type key to a factory producing a fresh simulated <see cref="IToolConnector"/> instance.</param>
    public InMemorySimulatedConnectorRegistry(IReadOnlyDictionary<string, Func<IToolConnector>> factories)
    {
        _inner = new InMemoryConnectorRegistry(factories);
    }

    /// <summary>Creates a new simulated connector instance for the given connector type.</summary>
    /// <param name="connectorType">The connector type key to resolve.</param>
    /// <returns>A fresh simulated <see cref="IToolConnector"/> instance.</returns>
    public IToolConnector CreateConnector(string connectorType) => _inner.CreateConnector(connectorType);

    /// <summary>Lists every connector type this process has a simulated registration for.</summary>
    /// <returns>The distinct set of registered connector type keys.</returns>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => _inner.GetRegisteredConnectorTypes();
}
