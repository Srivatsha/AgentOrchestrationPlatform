// File: INodeTypeCatalog.cs
// The read port for node type descriptors, so a host (the Platform API) serves them without referencing the Runner's
// Infrastructure project. StaticNodeTypeCatalog is the one implementation: it reads NodeTypeDescriptorCatalog.

namespace AgentPlatform.AgentRunner.Application.NodeTypes;

/// <summary>Reads the node type descriptors.</summary>
public interface INodeTypeCatalog
{
    /// <summary>Gets every node type descriptor in palette order.</summary>
    /// <returns>The descriptors.</returns>
    IReadOnlyList<NodeTypeDescriptor> GetAll();
}

/// <summary>The catalog backed by the static, deterministic <see cref="NodeTypeDescriptorCatalog"/>.</summary>
public sealed class StaticNodeTypeCatalog : INodeTypeCatalog
{
    /// <inheritdoc />
    public IReadOnlyList<NodeTypeDescriptor> GetAll() => NodeTypeDescriptorCatalog.All();
}
