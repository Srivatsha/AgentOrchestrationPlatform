// File: SimulatedBrowserConnectorContractTests.cs
// build-browser-engine part 2, BE-C55: the Browser connector's simulation fake (what Studio's dry run and the Platform API resolve through ISimulatedConnectorRegistry for the type
// BrowserAutomation) honors the shared connector contract, returns canned shapes without a browser, and never loads Playwright: this test project references no Playwright package, so
// an assembly named Microsoft.Playwright in the process after the calls would prove a load. The registry serves it for BrowserAutomation and the real registry does not.

using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Sessions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Contract;

/// <summary>Contract and BE-C55 tests of the simulated Browser connector.</summary>
public sealed class SimulatedBrowserConnectorContractTests : ToolConnectorContractTestsBase
{
    /// <inheritdoc />
    protected override IToolConnector CreateConnector() => new SimulatedBrowserConnector();

    /// <inheritdoc />
    protected override ISessionHandle CreateUsableSession() => new StaticSessionHandle(Guid.NewGuid(), "BrowserAutomation", isActive: false, connection: null);

    /// <inheritdoc />
    protected override string ValidArgumentsJson => """{"operation":"click","target":{"strictSelector":"#go"}}""";

    /// <inheritdoc />
    protected override string MalformedArgumentsJson => "{ not valid json";

    /// <summary>BE-C55: canned results of the right shape for the read operations, all marked untrusted and simulated, with no Playwright assembly in the process.</summary>
    [Fact]
    public async Task ReturnsCannedResultsWithoutPlaywright()
    {
        var connector = new SimulatedBrowserConnector();
        await connector.ConnectAsync(CreateUsableSession(), CancellationToken.None);

        foreach (var (operation, member) in new[] { ("open_browser", "sessionId"), ("get_text", "text"), ("get_attribute", "value"), ("get_page_url", "url"), ("element_exists", "exists"), ("extract_table", "rows"), ("type_into", "succeeded") })
        {
            var result = await connector.InvokeAsync(new ToolInvocationRequest(Guid.NewGuid(), "node", "{\"operation\":\"" + operation + "\",\"secureTextRef\":{\"credentialScope\":\"x\"}}"), CancellationToken.None);
            Assert.True(result.Success);
            var json = JsonNode.Parse(result.OutputJson!)!.AsObject();
            Assert.True(json.ContainsKey(member));
            Assert.True(json["untrusted"]!.GetValue<bool>());
            Assert.True(json["simulated"]!.GetValue<bool>());
        }

        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "Microsoft.Playwright");
        Assert.DoesNotContain(typeof(SimulatedBrowserConnector).Assembly.GetReferencedAssemblies(), a => a.Name == "Microsoft.Playwright");
    }
}
