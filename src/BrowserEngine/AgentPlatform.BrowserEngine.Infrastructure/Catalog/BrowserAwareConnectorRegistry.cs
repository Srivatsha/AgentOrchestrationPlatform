// File: BrowserAwareConnectorRegistry.cs
// A decorator over the process's IConnectorRegistry that adds ONE connector type, "BrowserAutomation", to the registered types, but ONLY when the Browser engine is
// registered in this process (BE-C27, BE-C46, BE-C50). The catalog's startup registration refuses a connector type the registry does not report, so a Runner whose engine is
// not registered (debug environment, browsers missing, not composed) never writes the 24 browser operations as Available. "BrowserAutomation" has no IToolConnector: the
// operations run inside the tool binding through BrowserToolRuntime, so CreateConnector("BrowserAutomation") throws KeyNotFoundException like any unregistered type.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;

namespace AgentPlatform.BrowserEngine.Infrastructure.Catalog;

/// <summary>Reports the BrowserAutomation connector type when the engine is registered.</summary>
public sealed class BrowserAwareConnectorRegistry : IConnectorRegistry
{
    private readonly IConnectorRegistry _inner;
    private readonly BrowserEngineRegistration _registration;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The registry of constructible connectors.</param>
    /// <param name="registration">Whether the engine is registered in this process.</param>
    public BrowserAwareConnectorRegistry(IConnectorRegistry inner, BrowserEngineRegistration registration)
    {
        _inner = inner;
        _registration = registration;
    }

    /// <inheritdoc/>
    /// <remarks>BrowserAutomation is not an IToolConnector, so it is never created here: the call throws KeyNotFoundException like an unregistered type.</remarks>
    public IToolConnector CreateConnector(string connectorType) =>
        string.Equals(connectorType, BrowserConstants.ConnectorType, StringComparison.Ordinal)
            ? throw new KeyNotFoundException($"No connector instance exists for type '{connectorType}': it runs inside the tool binding.")
            : _inner.CreateConnector(connectorType);

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() =>
        _registration.IsRegistered
            ? _inner.GetRegisteredConnectorTypes().Append(BrowserConstants.ConnectorType).Distinct(StringComparer.Ordinal).ToArray()
            : _inner.GetRegisteredConnectorTypes();
}
