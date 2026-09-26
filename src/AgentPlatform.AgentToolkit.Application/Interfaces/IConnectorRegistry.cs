// File: IConnectorRegistry.cs
// The in-process runtime resolution port component-technical-specification.md §10's DIP bullet
// names: "the Harness's IToolInvoker depends on IToolConnector abstractions resolved from an
// IConnectorRegistry, never a concrete PlaywrightConnector type." Deliberately separate from
// IConnectorCatalogStore (this file's sibling): this interface answers "give me a connector
// instance to use right now," backed by DI registrations in this process; the catalog store
// answers "what connector types exist and what do they support," backed by the
// connectors.ConnectorRegistry/ConnectorCapabilities SQL tables Studio's node palette reads. A
// Harness resolving a connector to actually invoke it never needs a database round-trip for that.

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Resolves a fresh <see cref="IToolConnector"/> instance for a given connector type, by DI
/// registration rather than a database lookup. Each resolution returns a new instance because a
/// connector instance carries per-session mutable state (see the base lifecycle's Connect/
/// Invoke/Disconnect sequence) and this component's "Do not" list requires exactly one session
/// per run per target — sharing one connector instance across concurrent runs would violate that.
/// </summary>
public interface IConnectorRegistry
{
    /// <summary>
    /// Creates a new, not-yet-connected connector instance for the given connector type.
    /// </summary>
    /// <param name="connectorType">The connector type key (e.g. "HttpApi") to resolve.</param>
    /// <returns>A fresh <see cref="IToolConnector"/> instance, ready to have <c>ConnectAsync</c> called on it.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no connector is registered under <paramref name="connectorType"/>.</exception>
    IToolConnector CreateConnector(string connectorType);

    /// <summary>Lists every connector type this process has a registration for.</summary>
    /// <returns>The distinct set of registered connector type keys.</returns>
    IReadOnlyCollection<string> GetRegisteredConnectorTypes();
}
