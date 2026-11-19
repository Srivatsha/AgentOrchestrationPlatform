// File: RelationalAwareConnectorRegistry.cs
// A decorator over the process's IConnectorRegistry that adds ONE connector type, "Relational", to the registered types (the same pattern as
// DocumentsAwareConnectorRegistry). The catalog's startup registration refuses a connector type the registry does not report, so a Runner composed
// WITHOUT AddRelationalEngine never writes the Relational rows as Available. "Relational" has no IToolConnector: the operations run inside the tool
// dispatch through RelationalToolRuntime, so CreateConnector("Relational") throws KeyNotFoundException like any unregistered type.
// Note: the type is reported when the engine is COMPOSED. Whether a provider is OPERATIONAL is decided per call (ENGINE_NOT_AVAILABLE), so a stub
// provider can never run a tool even though the catalog lists the connector.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Infrastructure.Catalog;

/// <summary>Reports the Relational connector type in addition to the inner registry's types.</summary>
public sealed class RelationalAwareConnectorRegistry : IConnectorRegistry
{
    private readonly IConnectorRegistry _inner;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The registry of constructible connectors.</param>
    public RelationalAwareConnectorRegistry(IConnectorRegistry inner) => _inner = inner;

    /// <inheritdoc/>
    /// <remarks>Relational is not an IToolConnector, so it is never created here: the call throws KeyNotFoundException like an unregistered type.</remarks>
    public IToolConnector CreateConnector(string connectorType) =>
        string.Equals(connectorType, RelationalConstants.ConnectorType, StringComparison.Ordinal)
            ? throw new KeyNotFoundException($"No connector instance exists for type '{connectorType}': it runs inside the tool binding.")
            : _inner.CreateConnector(connectorType);

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() =>
        _inner.GetRegisteredConnectorTypes()
            .Append(RelationalConstants.ConnectorType)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}
