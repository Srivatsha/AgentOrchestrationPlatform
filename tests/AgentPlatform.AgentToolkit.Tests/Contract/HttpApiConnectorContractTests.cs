// File: HttpApiConnectorContractTests.cs
// Proves the real HttpApiConnector honors the same lifecycle/error-classification contract every
// connector must pass (this chunk's Definition of Done). Built through the real DI extension
// (AddAgentToolkit) rather than constructing HttpApiConnector by hand, so this test suite also
// exercises the real named-HttpClient/Polly/SSRF-handler wiring, not just the class in isolation.
// Uses api.github.com as the allowlisted real network target - the same stable, free endpoint
// build-walking-skeleton's Tier 0 slice already validated, including its User-Agent-required
// gotcha (already addressed in AgentToolkitServiceCollectionExtensions).

using System.Collections.Generic;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Sessions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Contract;

/// <summary>Runs the shared connector contract suite against the real <see cref="HttpApiConnector"/>, built through the real DI extension, plus real-network- and SSRF-specific tests.</summary>
public sealed class HttpApiConnectorContractTests : ToolConnectorContractTestsBase, IDisposable
{
    private readonly ServiceProvider _serviceProvider;

    /// <summary>Builds a DI container wired via <c>AddAgentToolkit</c>, with "api.github.com" as the only allowlisted outbound host.</summary>
    public HttpApiConnectorContractTests()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentToolkit:AllowedHosts:0"] = "api.github.com"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddAgentToolkit(configuration);
        _serviceProvider = services.BuildServiceProvider();
    }

    /// <inheritdoc />
    protected override IToolConnector CreateConnector() => _serviceProvider.GetRequiredService<HttpApiConnector>();

    /// <inheritdoc />
    protected override ISessionHandle CreateUsableSession() =>
        new StaticSessionHandle(Guid.NewGuid(), "HttpApi", isActive: true, connection: new HttpConnectionInfo(BaseAddress: null, AuthorizationHeaderValue: null));

    /// <inheritdoc />
    protected override string ValidArgumentsJson => """{"method":"GET","url":"https://api.github.com/zen"}""";

    /// <inheritdoc />
    protected override string MalformedArgumentsJson => "{ not valid json";

    /// <summary>An inactive session must be refused at connect time — real-connector-specific (see the shared base class's own header for why this is not asserted universally).</summary>
    [Fact]
    public async Task ConnectAsync_WithInactiveSession_ThrowsSessionNotUsable()
    {
        // Real-connector-specific: unlike the simulated fake, the real connector must fail
        // closed on an inactive session rather than proceeding - this is the property the shared
        // base class deliberately does not assert universally (see its own header).
        var connector = CreateConnector();
        var inactiveSession = new StaticSessionHandle(Guid.NewGuid(), "HttpApi", isActive: false, connection: null);

        await Assert.ThrowsAsync<SessionNotUsableException>(
            () => connector.ConnectAsync(inactiveSession, CancellationToken.None));
    }

    /// <summary>A session opened for a different target type must be refused — attaching an HTTP connector to a non-HTTP session is a caller bug worth surfacing immediately.</summary>
    [Fact]
    public async Task ConnectAsync_WithMismatchedTargetType_ThrowsSessionNotUsable()
    {
        var connector = CreateConnector();
        var wrongTypeSession = new StaticSessionHandle(Guid.NewGuid(), "mainframe-tn3270", isActive: true, connection: null);

        await Assert.ThrowsAsync<SessionNotUsableException>(
            () => connector.ConnectAsync(wrongTypeSession, CancellationToken.None));
    }

    /// <summary>A real GET call to an allowlisted public host succeeds end to end, through the real named HttpClient, Polly policies, and SSRF-safe connect callback.</summary>
    [Fact]
    public async Task InvokeAsync_RealCallToAllowlistedHost_Succeeds()
    {
        var connector = CreateConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        var result = await connector.InvokeAsync(
            new ToolInvocationRequest(Guid.NewGuid(), "n1", ValidArgumentsJson), CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.OutputJson);
        Assert.Contains("\"statusCode\":200", result.OutputJson);
    }

    /// <summary>A target host outside the configured allowlist is rejected before any request is built — the core SSRF defense proven end to end.</summary>
    [Fact]
    public async Task InvokeAsync_TargetNotOnAllowlist_ReturnsTargetRejected_WithoutAttemptingConnection()
    {
        var connector = CreateConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        var result = await connector.InvokeAsync(
            new ToolInvocationRequest(Guid.NewGuid(), "n1", """{"method":"GET","url":"https://not-allowlisted.example.com/"}"""),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.TargetRejected, result.ErrorCategory);
    }

    /// <summary>Even a hostname explicitly allowlisted by name (a real operator misconfiguration risk) is still rejected once it resolves to loopback — the IP-classification check cannot be overridden by the name allowlist.</summary>
    [Fact]
    public async Task InvokeAsync_TargetResolvesToLoopback_ReturnsTargetRejected_EvenIfHostnameAllowlisted()
    {
        // Defense-in-depth proof: allowlist "localhost" by name, and confirm the connector still
        // refuses it, because the IP-classification check runs independently of the host-name
        // allowlist match (see OutboundUrlAllowlistPolicyTests for the policy-level equivalent).
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AgentToolkit:AllowedHosts:0"] = "localhost"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddAgentToolkit(configuration);
        await using var provider = services.BuildServiceProvider();
        var connector = provider.GetRequiredService<HttpApiConnector>();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        var result = await connector.InvokeAsync(
            new ToolInvocationRequest(Guid.NewGuid(), "n1", """{"method":"GET","url":"http://localhost:9999/"}"""),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(ConnectorErrorCategory.TargetRejected, result.ErrorCategory);
    }

    /// <summary>Disposes the DI container built for this test class.</summary>
    public void Dispose() => _serviceProvider.Dispose();
}
