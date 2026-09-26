// File: SimulatedHttpApiConnectorContractTests.cs
// Proves the simulation-mode fake honors the same lifecycle/error-classification contract as the
// real connector (this chunk's Definition of Done: "Contract test suite exists that any new
// connector must pass before being registered"). No DI container, no network - the simulated
// connector's whole point is needing neither.

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Infrastructure.Sessions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Contract;

/// <summary>Runs the shared connector contract suite against <see cref="SimulatedHttpApiConnector"/>, plus a few tests specific to what makes it a simulation.</summary>
public sealed class SimulatedHttpApiConnectorContractTests : ToolConnectorContractTestsBase
{
    /// <inheritdoc />
    protected override IToolConnector CreateConnector() =>
        new SimulatedHttpApiConnector(new DefaultOutputSummarizer(), Options.Create(new AgentToolkitOptions()));

    /// <inheritdoc />
    protected override ISessionHandle CreateUsableSession() =>
        // Deliberately IsActive=false and no connection payload - the simulated connector never
        // inspects either, which is exactly the behavior this contract suite (inherited, not
        // re-asserted here) does not require it to check.
        new StaticSessionHandle(Guid.NewGuid(), "HttpApi", isActive: false, connection: null);

    /// <inheritdoc />
    protected override string ValidArgumentsJson => """{"method":"GET","url":"https://example.invalid/anything"}""";

    /// <inheritdoc />
    protected override string MalformedArgumentsJson => "{ not valid json";

    /// <summary>A successful invocation returns a canned, deterministic result and never touches the network.</summary>
    [Fact]
    public async Task InvokeAsync_NeverMakesARealNetworkCall_AndReturnsSuccess()
    {
        var connector = new SimulatedHttpApiConnector(new DefaultOutputSummarizer(), Options.Create(new AgentToolkitOptions()));
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        var result = await connector.InvokeAsync(
            new Application.Dtos.ToolInvocationRequest(Guid.NewGuid(), "n1", ValidArgumentsJson), CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.OutputJson);
        Assert.Contains("simulated", result.OutputJson);
    }

    /// <summary>The simulation's internal call-count/last-request tracking (used by other chunks' tests) updates on every invocation.</summary>
    [Fact]
    public async Task InvokeAsync_TracksInvocationCountAndLastRequest_ForTestAssertions()
    {
        var connector = new SimulatedHttpApiConnector(new DefaultOutputSummarizer(), Options.Create(new AgentToolkitOptions()));
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);
        var request = new Application.Dtos.ToolInvocationRequest(Guid.NewGuid(), "n1", ValidArgumentsJson);

        await connector.InvokeAsync(request, CancellationToken.None);
        await connector.InvokeAsync(request, CancellationToken.None);

        Assert.Equal(2, connector.InvocationCount);
        Assert.Equal(request, connector.LastRequest);
    }
}
