// File: INodeExecutorRegistry.cs
// The port that lets the (Infrastructure-side) node-execution activity resolve the
// right INodeExecutor by node type without ever `new`-ing a concrete executor
// itself. This is what makes adding a node type an additive change: register one
// more INodeExecutor with the DI container and this registry sees it automatically
// - the activity and the orchestrator's core loop never change.

using AgentPlatform.Skeleton.Application.Exceptions;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>Resolves the <see cref="INodeExecutor"/> registered for a given node type.</summary>
public interface INodeExecutorRegistry
{
    /// <summary>Finds the executor that handles the given node type.</summary>
    /// <param name="nodeType">The node-type discriminator to resolve an executor for.</param>
    /// <returns>The matching <see cref="INodeExecutor"/>.</returns>
    /// <exception cref="WorkflowGraphExecutionException">Thrown when no registered executor answers <c>true</c> to <c>CanHandle(nodeType)</c>.</exception>
    INodeExecutor Resolve(string nodeType);
}
