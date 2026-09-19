// File: NodeExecutorRegistry.cs
// Concrete implementation of Application's INodeExecutorRegistry port. Its
// dependency on IEnumerable<INodeExecutor> (populated by DI from every registered
// executor) rather than a hardcoded switch is what satisfies the Open/Closed
// requirement: registering one more INodeExecutor implementation in the
// DependencyInjection extension is the entire change needed to add a node type.

using System.Collections.Generic;
using System.Linq;
using AgentPlatform.Skeleton.Application.Exceptions;
using AgentPlatform.Skeleton.Application.Interfaces;

namespace AgentPlatform.Skeleton.Infrastructure.ExternalServices;

/// <summary>Resolves an <see cref="INodeExecutor"/> from the full set registered in DI.</summary>
public sealed class NodeExecutorRegistry : INodeExecutorRegistry
{
    private readonly IReadOnlyList<INodeExecutor> _executors;

    /// <summary>Creates the registry over every <see cref="INodeExecutor"/> the DI container knows about.</summary>
    /// <param name="executors">All registered node executors, injected as a collection.</param>
    public NodeExecutorRegistry(IEnumerable<INodeExecutor> executors)
    {
        _executors = executors.ToList();
    }

    /// <summary>
    /// Finds the executor that handles the given node type.
    /// </summary>
    /// <param name="nodeType">The node-type discriminator to resolve an executor for.</param>
    /// <returns>The matching <see cref="INodeExecutor"/>.</returns>
    /// <exception cref="WorkflowGraphExecutionException">Thrown when no registered executor answers <c>true</c> to <c>CanHandle(nodeType)</c>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Scan the registered executors for the first one whose CanHandle
    ///    returns true for the requested node type.
    /// 2. If none match, fail loudly with the specific node type named, rather
    ///    than silently no-op-ing a node the graph author expected to run.
    /// </remarks>
    public INodeExecutor Resolve(string nodeType)
    {
        var executor = _executors.FirstOrDefault(e => e.CanHandle(nodeType));
        if (executor is null)
        {
            throw new WorkflowGraphExecutionException($"No registered INodeExecutor can handle node type '{nodeType}'.");
        }

        return executor;
    }
}
