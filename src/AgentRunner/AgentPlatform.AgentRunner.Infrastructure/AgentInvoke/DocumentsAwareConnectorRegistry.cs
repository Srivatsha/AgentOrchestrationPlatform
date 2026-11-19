// File: DocumentsAwareConnectorRegistry.cs
// A decorator over the process's IConnectorRegistry that adds ONE connector type, "Documents" (build-pdf-document-reading), to the list of registered types.
// It exists so the catalog's startup registration can tell whether THIS Runner really has the document runtime: the registration service refuses a
// connector type the registry does not report, so a Runner composed without AddDocumentReading never writes the Documents rows as Available.
// "Documents" has no IToolConnector: read_document runs inside PinnedToolBinding through ReadDocumentRuntime, so CreateConnector("Documents") throws
// KeyNotFoundException exactly as for any unregistered type (a tool of that type can never reach a connector through the generic path).

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Reports the Documents connector type in addition to the inner registry's types.</summary>
public sealed class DocumentsAwareConnectorRegistry : IConnectorRegistry
{
    private readonly IConnectorRegistry _inner;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The registry of constructible connectors.</param>
    public DocumentsAwareConnectorRegistry(IConnectorRegistry inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    /// <remarks>Documents is not an IToolConnector, so it is never created here: the call throws KeyNotFoundException like an unregistered type.</remarks>
    public IToolConnector CreateConnector(string connectorType) =>
        string.Equals(connectorType, ConnectorOperationRule.DocumentsConnectorType, StringComparison.Ordinal)
            ? throw new KeyNotFoundException($"No connector instance exists for type '{connectorType}': it runs inside the tool binding.")
            : _inner.CreateConnector(connectorType);

    /// <inheritdoc/>
    public IReadOnlyCollection<string> GetRegisteredConnectorTypes() =>
        _inner.GetRegisteredConnectorTypes()
            .Append(ConnectorOperationRule.DocumentsConnectorType)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}
