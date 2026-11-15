// File: IConnectorDefinitionSource.cs
// The port that supplies the connector definitions (data) this process's runtime connectors are registered with.
// The implementation reads manifests; the Runner's startup registration iterates the result. Kept in Application so the
// registration flow does not depend on where definitions are stored.

using AgentPlatform.AgentToolkit.Domain.Entities;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>Supplies the validated definitions of the connectors that have a runtime in this deployment.</summary>
public interface IConnectorDefinitionSource
{
    /// <summary>Gets every connector definition this deployment ships, each with its operations and schemas.</summary>
    /// <returns>The definitions, in a stable order.</returns>
    /// <exception cref="InvalidOperationException">Thrown when a shipped manifest is invalid; the message names the manifest and the problem.</exception>
    IReadOnlyList<ConnectorDefinition> GetDefinitions();
}
