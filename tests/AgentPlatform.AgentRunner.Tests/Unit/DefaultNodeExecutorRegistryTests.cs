// File: DefaultNodeExecutorRegistryTests.cs
// Unit tests for the real INodeExecutorRegistry implementation - proves OCP holds mechanically:
// adding a node type is purely additive registration, and an ambiguous/missing registration is a
// loud configuration error, never a silent "whichever came first."

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Exceptions;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using Xunit;

/// <summary>Exercises the real <see cref="DefaultNodeExecutorRegistry"/>.</summary>
public sealed class DefaultNodeExecutorRegistryTests
{
    /// <summary>A minimal <see cref="INodeExecutor"/> double that claims one fixed node type - used only to compose distinct registrations, never to stand in for the registry under test itself.</summary>
    private sealed class StubExecutor : INodeExecutor
    {
        private readonly string _nodeType;
        public StubExecutor(string nodeType) => _nodeType = nodeType;
        public bool CanHandle(string nodeType) => string.Equals(nodeType, _nodeType, StringComparison.Ordinal);
        public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken) =>
            Task.FromResult(NodeResult.Succeeded(context.NodeId, null, null));
    }

    /// <summary>Resolve returns the one executor whose CanHandle matches.</summary>
    [Fact]
    public void Resolve_OneMatch_ReturnsIt()
    {
        var registry = new DefaultNodeExecutorRegistry(new INodeExecutor[] { new StubExecutor("a"), new StubExecutor("b") });

        var resolved = registry.Resolve("b");

        Assert.True(resolved.CanHandle("b"));
    }

    /// <summary>An unregistered node type is a loud configuration error.</summary>
    [Fact]
    public void Resolve_NoMatch_Throws()
    {
        var registry = new DefaultNodeExecutorRegistry(new INodeExecutor[] { new StubExecutor("a") });

        Assert.Throws<WorkflowGraphExecutionException>(() => registry.Resolve("unknown"));
    }

    /// <summary>Two executors both claiming the same node type is an ambiguous configuration error, never silently resolved to the first one.</summary>
    [Fact]
    public void Resolve_TwoMatches_Throws()
    {
        var registry = new DefaultNodeExecutorRegistry(new INodeExecutor[] { new StubExecutor("a"), new StubExecutor("a") });

        Assert.Throws<WorkflowGraphExecutionException>(() => registry.Resolve("a"));
    }
}
