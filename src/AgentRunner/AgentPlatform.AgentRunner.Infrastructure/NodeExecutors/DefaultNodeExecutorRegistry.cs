// File: DefaultNodeExecutorRegistry.cs
// The one INodeExecutorRegistry implementation this chunk ships - a thin resolver over every
// INodeExecutor DI has registered (§7's DIP bullet: "the interpreter depends on
// INodeExecutorRegistry... to resolve an executor; it never news a concrete executor by type
// name"). Adding a node type is purely additive at the DI registration
// (AgentRunnerInfrastructureServiceCollectionExtensions.cs): register one more INodeExecutor and
// this registry sees it automatically (OCP) - this class itself never changes.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Domain.Exceptions;

/// <summary>Resolves the registered <see cref="INodeExecutor"/> that answers <c>true</c> to <c>CanHandle</c> for a given node type.</summary>
public sealed class DefaultNodeExecutorRegistry : INodeExecutorRegistry
{
    private readonly IReadOnlyList<INodeExecutor> _executors;

    /// <summary>Creates the registry over every <see cref="INodeExecutor"/> DI has registered.</summary>
    /// <param name="executors">Every registered executor - order does not matter, since exactly one is expected to answer <c>true</c> for any given node type.</param>
    public DefaultNodeExecutorRegistry(IEnumerable<INodeExecutor> executors)
    {
        _executors = executors.ToList();
    }

    /// <inheritdoc/>
    /// <exception cref="WorkflowGraphExecutionException">Thrown when no registered executor, or more than one, answers <c>true</c> for <paramref name="nodeType"/> - an ambiguous registration is a configuration error worth surfacing loudly, never silently resolved to "whichever came first."</exception>
    public INodeExecutor Resolve(string nodeType)
    {
        var matches = _executors.Where(e => e.CanHandle(nodeType)).ToList();

        return matches.Count switch
        {
            0 => throw new WorkflowGraphExecutionException($"No INodeExecutor is registered to handle node type '{nodeType}'."),
            1 => matches[0],
            _ => throw new WorkflowGraphExecutionException($"More than one INodeExecutor claims to handle node type '{nodeType}' ({matches.Count} matches) - registration is ambiguous.")
        };
    }
}
