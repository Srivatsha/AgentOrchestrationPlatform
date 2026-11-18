// File: ToolkitActionNodeExecutorTests.cs
// Unit tests for the real ToolkitActionNodeExecutor, isolated from DTF and from the real
// Runtime/Toolkit/Credential Broker pipeline via fakes for ISessionProvider/IConnectorRegistry/
// IToolConnector - the real composed pipeline is exercised for real, separately, in
// Infrastructure/ToolkitActionNodeExecutorRealIntegrationTests.cs and in the big replay test.
// This test's own focus is this executor's OWN logic: session open/close ordering (always
// closed in `finally`, even on failure) and error-category mapping.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using IToolkitSessionHandle = AgentPlatform.AgentToolkit.Application.Interfaces.ISessionHandle;

/// <summary>Exercises the real <see cref="ToolkitActionNodeExecutor"/> against fakes for every collaborator it composes.</summary>
public sealed class ToolkitActionNodeExecutorTests
{
    /// <summary>A minimal fake Runtime session handle - never a real credential-broker-backed session.</summary>
    private sealed class FakeSessionHandle : IRuntimeSessionHandle
    {
        public SessionId Id { get; } = SessionId.NewSessionId();
        public RunId RunId { get; init; }
        public string TargetType { get; init; } = "HttpApi";
        public DateTimeOffset CredentialExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(5);
        public bool IsOpen { get; init; } = true;
        /// <inheritdoc />
        public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>A fake <see cref="ISessionProvider"/> recording open/close calls, standing in for the real Credential-Broker-backed <c>HttpApiSessionProvider</c>.</summary>
    private sealed class FakeSessionProvider : ISessionProvider
    {
        public string TargetType => "HttpApi";
        public bool OpenCalled { get; private set; }
        public bool CloseCalled { get; private set; }
        public bool ThrowOnOpen { get; set; }
        public IRuntimeSessionHandle? OpenedHandle { get; private set; }

        /// <inheritdoc />
        public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct)
        {
            if (ThrowOnOpen)
            {
                throw new InvalidOperationException("simulated credential broker failure");
            }

            OpenCalled = true;
            OpenedHandle = new FakeSessionHandle { RunId = request.RunId, TargetType = request.TargetType };
            return Task.FromResult(OpenedHandle);
        }

        /// <inheritdoc />
        public Task CloseAsync(IRuntimeSessionHandle handle)
        {
            CloseCalled = true;
            return Task.CompletedTask;
        }
    }

    /// <summary>A fake connector recording connect/invoke/disconnect calls, standing in for the real <c>HttpApiConnector</c>.</summary>
    private sealed class FakeConnector : IToolConnector
    {
        public string ConnectorType => "HttpApi";
        public bool ConnectCalled { get; private set; }
        public bool DisconnectCalled { get; private set; }
        public ToolInvocationResult ResultToReturn { get; set; } = ToolInvocationResult.Ok("{\"ok\":true}", wasTruncated: false);
        public bool ThrowOnInvoke { get; set; }

        /// <inheritdoc />
        public Task ConnectAsync(IToolkitSessionHandle session, CancellationToken ct)
        {
            ConnectCalled = true;
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            if (ThrowOnInvoke)
            {
                throw new InvalidOperationException("simulated connector failure");
            }

            return Task.FromResult(ResultToReturn);
        }

        /// <inheritdoc />
        public Task DisconnectAsync()
        {
            DisconnectCalled = true;
            return Task.CompletedTask;
        }
    }

    /// <summary>A fake registry always returning one fixed fake connector, so the test can assert on it after the fact.</summary>
    private sealed class FakeConnectorRegistry : IConnectorRegistry
    {
        public FakeConnector Connector { get; } = new();
        /// <inheritdoc />
        public IToolConnector CreateConnector(string connectorType) => Connector;
        /// <inheritdoc />
        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    /// <summary>Builds a fixed <see cref="NodeContext"/> for an "ExtractData"-style toolkit.http node, pointed at a local test-only target URL.</summary>
    /// <returns>A <see cref="NodeContext"/> ready to pass to <see cref="ToolkitActionNodeExecutor.ExecuteAsync"/>.</returns>
    private static NodeContext BuildContext() => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: "ExtractData",
        NodeType: ToolkitActionNodeExecutor.NodeType,
        Properties: new Dictionary<string, string> { ["Url"] = "http://localhost:9999/echo", ["Method"] = "GET" },
        NodeVisitCount: 1,
        PreviousOutputPayloadJson: null,
        ExternalEventPayloadJson: null);

    /// <summary>A successful call opens the session, connects, invokes, then always disconnects and closes - in that order.</summary>
    [Fact]
    public async Task ExecuteAsync_Success_OpensConnectsInvokesThenAlwaysTearsDown()
    {
        var sessionProvider = new FakeSessionProvider();
        var registry = new FakeConnectorRegistry();
        var sut = new ToolkitActionNodeExecutor(sessionProvider, registry, new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);

        var result = await sut.ExecuteAsync(BuildContext(), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.True(sessionProvider.OpenCalled);
        Assert.True(sessionProvider.CloseCalled);
        Assert.True(registry.Connector.ConnectCalled);
        Assert.True(registry.Connector.DisconnectCalled);
    }

    /// <summary>Collects every formatted log line, so a test can assert what never reached the log.</summary>
    private sealed class CapturingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<string> Lines { get; } = new();

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    /// <summary>A URL can carry a bound secret in its query or path, so the log may name only the host.</summary>
    [Fact]
    public async Task ExecuteAsync_LogsOnlyTheHost_NeverTheResolvedUrl()
    {
        var logger = new CapturingLogger<ToolkitActionNodeExecutor>();
        var sut = new ToolkitActionNodeExecutor(new FakeSessionProvider(), new FakeConnectorRegistry(), new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), logger);
        var context = BuildContext() with
        {
            Properties = new Dictionary<string, string> { ["Url"] = "https://api.example.test/v1/SECRETPATH?key=SECRETKEY", ["Method"] = "GET" }
        };

        await sut.ExecuteAsync(context, CancellationToken.None);

        var log = string.Join("\n", logger.Lines);
        Assert.Contains("api.example.test", log);
        Assert.DoesNotContain("SECRETKEY", log);
        Assert.DoesNotContain("SECRETPATH", log);
    }

    /// <summary>A failure to open a session is a categorized CredentialFailure, never an uncaught exception, and never attempts to connect a connector.</summary>
    [Fact]
    public async Task ExecuteAsync_SessionOpenFails_ReturnsCredentialFailure()
    {
        var sessionProvider = new FakeSessionProvider { ThrowOnOpen = true };
        var registry = new FakeConnectorRegistry();
        var sut = new ToolkitActionNodeExecutor(sessionProvider, registry, new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);

        var result = await sut.ExecuteAsync(BuildContext(), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.CredentialFailure, result.ErrorCategory);
        Assert.False(registry.Connector.ConnectCalled);
    }

    /// <summary>An exception during invocation is still caught, categorized, and the session/connector are still torn down - never a leaked open session on failure.</summary>
    [Fact]
    public async Task ExecuteAsync_InvokeThrows_TeardownStillRuns()
    {
        var sessionProvider = new FakeSessionProvider();
        var registry = new FakeConnectorRegistry();
        registry.Connector.ThrowOnInvoke = true;
        var sut = new ToolkitActionNodeExecutor(sessionProvider, registry, new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);

        var result = await sut.ExecuteAsync(BuildContext(), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Unknown, result.ErrorCategory);
        Assert.True(registry.Connector.DisconnectCalled);
        Assert.True(sessionProvider.CloseCalled);
    }

    /// <summary>A reader that reports the operation as internal (an engine-only entry such as HttpApi 'definition').</summary>
    private sealed class InternalOperationReader : AgentPlatform.AgentCatalog.Application.Interfaces.IConnectorAvailabilityReader
    {
        /// <inheritdoc/>
        public Task<AgentPlatform.AgentCatalog.Application.Interfaces.ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentPlatform.AgentCatalog.Application.Interfaces.ConnectorAvailability(connectorType, operationKey, "Available", true, OperationIsInternal: true));
    }

    /// <summary>A node that names an internal operation directly is refused with OPERATION_NOT_AVAILABLE before any session, credential or connector is touched.</summary>
    [Fact]
    public async Task ExecuteAsync_InternalOperation_IsRefusedWithOperationNotAvailable_AndNothingRuns()
    {
        var sessionProvider = new FakeSessionProvider();
        var registry = new FakeConnectorRegistry();
        var sut = new ToolkitActionNodeExecutor(sessionProvider, registry, new InternalOperationReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);
        var context = BuildContext() with { Properties = new Dictionary<string, string> { ["ConnectorType"] = "HttpApi", ["ConnectorOperationKey"] = "definition" } };

        var result = await sut.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.StartsWith("OPERATION_NOT_AVAILABLE", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(sessionProvider.OpenCalled);
        Assert.False(registry.Connector.ConnectCalled);
    }

    /// <summary>A connector-reported TargetRejected failure maps onto this component's ToolFailure category.</summary>
    [Fact]
    public async Task ExecuteAsync_ConnectorReportsTargetRejected_MapsToToolFailure()
    {
        var sessionProvider = new FakeSessionProvider();
        var registry = new FakeConnectorRegistry();
        registry.Connector.ResultToReturn = ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, "400 Bad Request");
        var sut = new ToolkitActionNodeExecutor(sessionProvider, registry, new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);

        var result = await sut.ExecuteAsync(BuildContext(), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.ToolFailure, result.ErrorCategory);
    }
}
