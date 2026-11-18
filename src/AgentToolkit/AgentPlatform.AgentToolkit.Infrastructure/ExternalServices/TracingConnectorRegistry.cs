// File: TracingConnectorRegistry.cs
// Registry decorator: every connector the real registry creates is wrapped in TracingToolConnector, so all
// callers of the Toolkit get "tool.call" spans without any caller changing. See TracingToolConnector.

using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>An <see cref="IConnectorRegistry"/> whose connectors are traced.</summary>
public sealed class TracingConnectorRegistry : IConnectorRegistry
{
    private readonly IConnectorRegistry _inner;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The real registry.</param>
    public TracingConnectorRegistry(IConnectorRegistry inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Ask the real registry for the connector (its unknown-type failure propagates unchanged).
    /// 2. Return it wrapped in a TracingToolConnector.
    /// </remarks>
    public IToolConnector CreateConnector(string connectorType) => new TracingToolConnector(_inner.CreateConnector(connectorType));

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => _inner.GetRegisteredConnectorTypes();
}
