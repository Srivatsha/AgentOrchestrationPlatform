// File: ToolConnectorContractTestsBase.cs
// The shared contract-test suite every IToolConnector implementation must pass before being
// registered, per this chunk's Definition of Done ("Contract test suite exists that any new
// connector must pass before being registered - lifecycle compliance, error classification").
// A future connector (Playwright/CDP, mainframe, thick-client) subclasses this and supplies its
// own valid/malformed argument samples; it inherits every test below for free and the dispatch
// code (Runner/Harness) can trust that any registered connector honors the same lifecycle rules
// this suite checks. Deliberately does NOT include an "inactive session is rejected" test here -
// see HttpApiConnectorContractTests.cs's own additional test for why that is a real-connector-
// specific assertion, not a universal one (a simulation-mode fake legitimately never needs a
// real session at all).

using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Contract;

/// <summary>Base class for a connector's contract-compliance test suite. Subclass and implement the four abstract members with a concrete connector's setup.</summary>
public abstract class ToolConnectorContractTestsBase
{
    /// <summary>Creates a fresh, not-yet-connected connector instance under test.</summary>
    protected abstract IToolConnector CreateConnector();

    /// <summary>Creates a session handle suitable for a successful <c>ConnectAsync</c> call against the connector under test.</summary>
    protected abstract ISessionHandle CreateUsableSession();

    /// <summary>Well-formed arguments JSON the connector under test can execute without error.</summary>
    protected abstract string ValidArgumentsJson { get; }

    /// <summary>Malformed arguments JSON the connector under test cannot deserialize.</summary>
    protected abstract string MalformedArgumentsJson { get; }

    /// <summary>Builds a minimal <see cref="ToolInvocationRequest"/> carrying the given arguments JSON, for use by every test below.</summary>
    /// <param name="argumentsJson">The arguments JSON to embed in the request.</param>
    /// <returns>A request with fresh correlation identifiers.</returns>
    private static ToolInvocationRequest MakeRequest(string argumentsJson) => new(Guid.NewGuid(), "test-node", argumentsJson);

    /// <summary>Calling <c>InvokeAsync</c> before <c>ConnectAsync</c> must throw <see cref="ConnectorNotConnectedException"/>, for every connector.</summary>
    [Fact]
    public async Task InvokeAsync_BeforeConnect_ThrowsConnectorNotConnected()
    {
        var connector = CreateConnector();

        await Assert.ThrowsAsync<ConnectorNotConnectedException>(
            () => connector.InvokeAsync(MakeRequest(ValidArgumentsJson), CancellationToken.None));
    }

    /// <summary>Calling <c>ConnectAsync</c> a second time on an already-connected instance must throw <see cref="ConnectorAlreadyConnectedException"/>, for every connector.</summary>
    [Fact]
    public async Task ConnectAsync_CalledTwice_ThrowsConnectorAlreadyConnected()
    {
        var connector = CreateConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        await Assert.ThrowsAsync<ConnectorAlreadyConnectedException>(
            () => connector.ConnectAsync(CreateUsableSession(), CancellationToken.None));
    }

    /// <summary>Calling <c>InvokeAsync</c> after <c>DisconnectAsync</c> has run must throw <see cref="ConnectorNotConnectedException"/>, for every connector.</summary>
    [Fact]
    public async Task DisconnectAsync_ThenInvokeAsync_ThrowsConnectorNotConnected()
    {
        var connector = CreateConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);
        await connector.DisconnectAsync();

        await Assert.ThrowsAsync<ConnectorNotConnectedException>(
            () => connector.InvokeAsync(MakeRequest(ValidArgumentsJson), CancellationToken.None));
    }

    /// <summary>Calling <c>DisconnectAsync</c> on a connector that was never connected must be a harmless no-op, for every connector.</summary>
    [Fact]
    public async Task DisconnectAsync_WhenNeverConnected_DoesNotThrow()
    {
        var connector = CreateConnector();

        var exception = await Record.ExceptionAsync(() => connector.DisconnectAsync());

        Assert.Null(exception);
    }

    /// <summary>Invoking with malformed arguments JSON must classify as <see cref="ConnectorErrorCategory.TargetRejected"/>, for every connector — a malformed request can never succeed on retry.</summary>
    [Fact]
    public async Task InvokeAsync_WithMalformedArguments_ReturnsTargetRejected()
    {
        var connector = CreateConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        var result = await connector.InvokeAsync(MakeRequest(MalformedArgumentsJson), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.TargetRejected, result.ErrorCategory);
    }

    /// <summary>Every connector must expose a non-empty <c>ConnectorType</c> key.</summary>
    [Fact]
    public void ConnectorType_IsNotNullOrEmpty()
    {
        var connector = CreateConnector();

        Assert.False(string.IsNullOrWhiteSpace(connector.ConnectorType));
    }
}
