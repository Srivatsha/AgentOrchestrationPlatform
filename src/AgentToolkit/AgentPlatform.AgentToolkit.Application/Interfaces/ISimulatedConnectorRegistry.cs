// File: ISimulatedConnectorRegistry.cs
// A distinct marker contract (same member shape as IConnectorRegistry) so Studio's dry-run
// feature can ask for a simulation-backed connector without threading an "isSimulation" boolean
// through every call site that resolves a connector. DI registers two separate
// InMemoryConnectorRegistry instances behind these two interfaces - one factory map pointing at
// real connectors, one pointing at their simulated counterparts - so resolving through the wrong
// interface is a compile-time distinction, not a runtime flag that could be forgotten.

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>Resolves the simulation-mode counterpart of a connector type, for Studio's dry-run feature and for other chunks' tests.</summary>
public interface ISimulatedConnectorRegistry : IConnectorRegistry
{
}
