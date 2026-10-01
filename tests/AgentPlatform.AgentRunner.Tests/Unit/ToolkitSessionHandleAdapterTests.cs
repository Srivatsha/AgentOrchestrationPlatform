// File: ToolkitSessionHandleAdapterTests.cs
// Unit test for the real resolution to this chunk's headline ISessionHandle integration gap -
// ToolkitSessionHandleAdapter.cs's own header documents the mapping this test asserts directly:
// Toolkit.IsActive <- Runtime.IsOpen, Toolkit.RunId <- Runtime.RunId.Value,
// Toolkit.TargetType <- Runtime.TargetType, Toolkit.GetConnection<T>() <- the Runtime handle's own
// IConnectionPayloadCarrier.ConnectionPayload. A fake Runtime ISessionHandle stands in here only
// because a real one requires a real, open Agent Runtime session (exercised for real in
// Infrastructure/HttpApiSessionProviderRealIntegrationTests.cs instead) - this test's own subject,
// the ADAPTER itself, is the real, non-faked ToolkitSessionHandleAdapter class.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRuntime.Domain.ValueObjects;
using AgentPlatform.AgentToolkit.Application.Dtos;

using Xunit;

using RuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;

/// <summary>Exercises the real <see cref="ToolkitSessionHandleAdapter"/> over a hand-built fake Runtime session handle.</summary>
public sealed class ToolkitSessionHandleAdapterTests
{
    /// <summary>A minimal fake Runtime <see cref="RuntimeSessionHandle"/> plus <see cref="IConnectionPayloadCarrier"/>, standing in only because opening a real Runtime session requires a real Credential Broker call (exercised for real elsewhere).</summary>
    private sealed class FakeRuntimeSessionHandle : RuntimeSessionHandle, IConnectionPayloadCarrier
    {
        public required SessionId Id { get; init; }
        public required RunId RunId { get; init; }
        public required string TargetType { get; init; }
        public DateTimeOffset CredentialExpiresAt { get; init; }
        public bool IsOpen { get; init; }
        public object? ConnectionPayload { get; init; }

        public Task<string> ExecuteCommandAsync(string command, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>IsActive is mapped from IsOpen, in both directions of that boolean.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsActive_MapsFromIsOpen(bool isOpen)
    {
        var runtimeHandle = new FakeRuntimeSessionHandle
        {
            Id = SessionId.NewSessionId(),
            RunId = new RunId(Guid.NewGuid()),
            TargetType = "HttpApi",
            IsOpen = isOpen
        };

        var adapter = new ToolkitSessionHandleAdapter(runtimeHandle);

        Assert.Equal(isOpen, adapter.IsActive);
    }

    /// <summary>RunId unwraps the Runtime side's own strongly-typed RunId value object to the bare Guid the Toolkit's own ISessionHandle shape expects.</summary>
    [Fact]
    public void RunId_UnwrapsRuntimeRunIdValue()
    {
        var runId = Guid.NewGuid();
        var runtimeHandle = new FakeRuntimeSessionHandle
        {
            Id = SessionId.NewSessionId(),
            RunId = new RunId(runId),
            TargetType = "HttpApi",
            IsOpen = true
        };

        var adapter = new ToolkitSessionHandleAdapter(runtimeHandle);

        Assert.Equal(runId, adapter.RunId);
    }

    /// <summary>TargetType passes through unchanged - already the same shape on both sides.</summary>
    [Fact]
    public void TargetType_PassesThrough()
    {
        var runtimeHandle = new FakeRuntimeSessionHandle
        {
            Id = SessionId.NewSessionId(),
            RunId = new RunId(Guid.NewGuid()),
            TargetType = "HttpApi",
            IsOpen = true
        };

        var adapter = new ToolkitSessionHandleAdapter(runtimeHandle);

        Assert.Equal("HttpApi", adapter.TargetType);
    }

    /// <summary>GetConnection&lt;T&gt; reads the Runtime handle's IConnectionPayloadCarrier.ConnectionPayload via a safe cast, never reflection.</summary>
    [Fact]
    public void GetConnection_ReadsConnectionPayloadCarrier()
    {
        var connectionInfo = new HttpConnectionInfo(new Uri("http://localhost:9000"), "Bearer abc");
        var runtimeHandle = new FakeRuntimeSessionHandle
        {
            Id = SessionId.NewSessionId(),
            RunId = new RunId(Guid.NewGuid()),
            TargetType = "HttpApi",
            IsOpen = true,
            ConnectionPayload = connectionInfo
        };

        var adapter = new ToolkitSessionHandleAdapter(runtimeHandle);

        var resolved = adapter.GetConnection<HttpConnectionInfo>();

        Assert.Same(connectionInfo, resolved);
    }

    /// <summary>GetConnection&lt;T&gt; returns null (never throws) when no payload of the requested type is attached.</summary>
    [Fact]
    public void GetConnection_WrongOrMissingType_ReturnsNull()
    {
        var runtimeHandle = new FakeRuntimeSessionHandle
        {
            Id = SessionId.NewSessionId(),
            RunId = new RunId(Guid.NewGuid()),
            TargetType = "HttpApi",
            IsOpen = true,
            ConnectionPayload = null
        };

        var adapter = new ToolkitSessionHandleAdapter(runtimeHandle);

        Assert.Null(adapter.GetConnection<HttpConnectionInfo>());
    }
}
