// File: InMemoryConnectorRegistryTests.cs
// Unit tests for the in-process runtime resolver - in particular, the "each resolution is a
// fresh instance" guarantee IConnectorRegistry's own doc comment requires (a shared connector
// instance across concurrent runs would violate the one-session-per-run-per-target rule).

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Infrastructure.Registry;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Registry;

/// <summary>Unit tests for the in-process runtime connector resolver.</summary>
public sealed class InMemoryConnectorRegistryTests
{
    /// <summary>A minimal, real <see cref="IToolConnector"/> stub used only to verify registry resolution mechanics, independent of any real connector's behavior.</summary>
    private sealed class StubConnector : IToolConnector
    {
        /// <inheritdoc />
        public string ConnectorType => "Stub";
        /// <inheritdoc />
        public Task ConnectAsync(ISessionHandle session, CancellationToken ct) => Task.CompletedTask;
        /// <inheritdoc />
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct) =>
            Task.FromResult(ToolInvocationResult.Ok("{}", false));
        /// <inheritdoc />
        public Task DisconnectAsync() => Task.CompletedTask;
    }

    /// <summary>Resolving a known connector type returns a working instance.</summary>
    [Fact]
    public void CreateConnector_KnownType_ReturnsInstance()
    {
        var registry = new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>
        {
            ["Stub"] = () => new StubConnector()
        });

        var connector = registry.CreateConnector("Stub");

        Assert.Equal("Stub", connector.ConnectorType);
    }

    /// <summary>Each resolution returns a fresh instance — a shared singleton would violate the one-session-per-run-per-target rule.</summary>
    [Fact]
    public void CreateConnector_CalledTwice_ReturnsDistinctInstances()
    {
        var registry = new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>
        {
            ["Stub"] = () => new StubConnector()
        });

        var first = registry.CreateConnector("Stub");
        var second = registry.CreateConnector("Stub");

        Assert.NotSame(first, second);
    }

    /// <summary>Resolving an unregistered connector type throws with the registered types listed, for a clear diagnostic.</summary>
    [Fact]
    public void CreateConnector_UnknownType_ThrowsKeyNotFound()
    {
        var registry = new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>());

        Assert.Throws<KeyNotFoundException>(() => registry.CreateConnector("DoesNotExist"));
    }

    /// <summary>Lists every connector type this registry was constructed with.</summary>
    [Fact]
    public void GetRegisteredConnectorTypes_ReturnsAllKeys()
    {
        var registry = new InMemoryConnectorRegistry(new Dictionary<string, Func<IToolConnector>>
        {
            ["A"] = () => new StubConnector(),
            ["B"] = () => new StubConnector()
        });

        var types = registry.GetRegisteredConnectorTypes();

        Assert.Equal(new[] { "A", "B" }, types.OrderBy(t => t));
    }
}
