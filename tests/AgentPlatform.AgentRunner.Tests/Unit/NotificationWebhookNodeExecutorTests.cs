// File: NotificationWebhookNodeExecutorTests.cs
// Proves notify.webhook really sends through the Toolkit HTTP path: the REAL
// NotificationWebhookNodeExecutor delegating to the REAL ToolkitActionNodeExecutor, with only the
// Runtime session provider and the connector faked (the same seams ToolkitActionNodeExecutorTests
// fakes). The real allowlist / credential-broker / HTTP pipeline is covered by the Toolkit's own
// tests and ToolkitActionNodeExecutorRealIntegrationTests.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRuntime.Application.Interfaces;
using AgentPlatform.AgentRuntime.Application.Models;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using IRuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using IToolkitSessionHandle = AgentPlatform.AgentToolkit.Application.Interfaces.ISessionHandle;

/// <summary>Tests for <see cref="NotificationWebhookNodeExecutor"/>.</summary>
public sealed class NotificationWebhookNodeExecutorTests
{
    private sealed class Handle : IRuntimeSessionHandle
    {
        public SessionId Id { get; } = SessionId.NewSessionId();
        public RunId RunId { get; init; }
        public string TargetType { get; init; } = "HttpApi";
        public DateTimeOffset CredentialExpiresAt { get; } = DateTimeOffset.UtcNow.AddMinutes(5);
        public bool IsOpen => true;
        /// <inheritdoc />
        public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Sessions : ISessionProvider
    {
        public string TargetType => "HttpApi";
        /// <inheritdoc />
        public Task<IRuntimeSessionHandle> OpenAsync(SessionRequest request, CancellationToken ct) =>
            Task.FromResult<IRuntimeSessionHandle>(new Handle { RunId = request.RunId });
        /// <inheritdoc />
        public Task CloseAsync(IRuntimeSessionHandle handle) => Task.CompletedTask;
    }

    private sealed class CapturingConnector : IToolConnector
    {
        public string ConnectorType => "HttpApi";
        public string? CapturedArguments { get; private set; }
        public ToolInvocationResult Result { get; set; } = ToolInvocationResult.Ok("{\"statusCode\":200}", wasTruncated: false);
        /// <inheritdoc />
        public Task ConnectAsync(IToolkitSessionHandle session, CancellationToken ct) => Task.CompletedTask;
        /// <inheritdoc />
        public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
        {
            CapturedArguments = request.ArgumentsJson;
            return Task.FromResult(Result);
        }
        /// <inheritdoc />
        public Task DisconnectAsync() => Task.CompletedTask;
    }

    private sealed class Registry : IConnectorRegistry
    {
        public CapturingConnector Connector { get; } = new();
        /// <inheritdoc />
        public IToolConnector CreateConnector(string connectorType) => Connector;
        /// <inheritdoc />
        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    /// <summary>Builds the executor over fakes, returning the connector registry so a test can inspect the call.</summary>
    private static (NotificationWebhookNodeExecutor Sut, Registry Registry) Build()
    {
        var registry = new Registry();
        var toolkit = new ToolkitActionNodeExecutor(new Sessions(), registry, new AgentPlatform.AgentRunner.Tests.TestSupport.AlwaysAvailableConnectorReader(), NullLogger<ToolkitActionNodeExecutor>.Instance);
        return (new NotificationWebhookNodeExecutor(toolkit), registry);
    }

    /// <summary>Builds a node context with the given properties.</summary>
    private static NodeContext Ctx(params (string, string)[] props) => new(
        Guid.NewGuid(), Guid.NewGuid(), "notify", "notify.webhook", props.ToDictionary(p => p.Item1, p => p.Item2), 1, null, null);

    /// <summary>The webhook is POSTed to the configured URL with a JSON body carrying the message.</summary>
    [Fact]
    public async Task Execute_PostsJsonMessageToWebhookUrl()
    {
        var (sut, registry) = Build();

        var result = await sut.ExecuteAsync(Ctx(("WebhookUrl", "https://hooks.example.com/abc"), ("Message", "Run finished"), ("Title", "Done")), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        var args = JsonDocument.Parse(registry.Connector.CapturedArguments!).RootElement;
        Assert.Equal("POST", args.GetProperty("Method").GetString());
        Assert.Equal("https://hooks.example.com/abc", args.GetProperty("Url").GetString());
        var body = JsonDocument.Parse(args.GetProperty("Body").GetString()!).RootElement;
        Assert.Equal("Run finished", body.GetProperty("text").GetString());
        Assert.Equal("Done", body.GetProperty("title").GetString());
    }

    /// <summary>A connector failure (e.g. allowlist rejection, non-2xx) is the node's failure, so OnFailure edges and retry policy see it.</summary>
    [Fact]
    public async Task Execute_ConnectorFailure_FailsNode()
    {
        var (sut, registry) = Build();
        registry.Connector.Result = ToolInvocationResult.Failure(AgentPlatform.AgentToolkit.Domain.Enums.ConnectorErrorCategory.TargetRejected, "403");

        var result = await sut.ExecuteAsync(Ctx(("WebhookUrl", "https://hooks.example.com/abc"), ("Message", "x")), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
    }

    /// <summary>Missing configuration is a Validation failure, never a silent no-op.</summary>
    [Theory]
    [InlineData("WebhookUrl")]
    [InlineData("Message")]
    public async Task Execute_MissingRequiredProperty_FailsValidation(string missing)
    {
        var (sut, registry) = Build();
        var props = new[] { ("WebhookUrl", "https://hooks.example.com/abc"), ("Message", "x") }.Where(p => p.Item1 != missing).ToArray();

        var result = await sut.ExecuteAsync(Ctx(props), CancellationToken.None);

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Null(registry.Connector.CapturedArguments);
    }
}
