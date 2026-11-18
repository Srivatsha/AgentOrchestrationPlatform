// File: INodeExecutorRegistry.cs
// The port that lets the (Infrastructure-side) node-execution activity resolve the right
// INodeExecutor by node type without ever `new`-ing a concrete executor itself (§7's DIP bullet:
// "the interpreter depends on INodeExecutorRegistry... to resolve an executor; it never news a
// concrete executor by type name"). Adding a node type is purely additive: register one more
// INodeExecutor and this registry sees it automatically (OCP) - the activity and the
// orchestrator's core loop never change.

using AgentPlatform.AgentRunner.Domain.Exceptions;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Resolves the <see cref="INodeExecutor"/> registered for a given node type.</summary>
public interface INodeExecutorRegistry
{
    /// <summary>Finds the executor that handles the given node type.</summary>
    /// <param name="nodeType">The node-type discriminator to resolve an executor for.</param>
    /// <returns>The matching <see cref="INodeExecutor"/>.</returns>
    /// <exception cref="WorkflowGraphExecutionException">Thrown when no registered executor answers <c>true</c> to <c>CanHandle(nodeType)</c>.</exception>
    INodeExecutor Resolve(string nodeType);
}
