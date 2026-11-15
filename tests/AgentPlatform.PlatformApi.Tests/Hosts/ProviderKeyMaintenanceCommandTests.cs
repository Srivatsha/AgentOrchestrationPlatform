// File: ProviderKeyMaintenanceCommandTests.cs
// Tests of the Platform API's operator command-line switches for provider-key encryption maintenance (K5), run against a REAL
// host built by WebApplicationFactory over the test database (the host is built but never started listening by the command):
// the switches are recognised, the counts mode reads the key tables and exits 0, and a malformed --max-rows exits 2
// (rotation itself is covered against the real store in the LlmGateway tests; it is not run here because the host picks up the developer's user-secrets).

using AgentPlatform.PlatformApi;

using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Operator maintenance switches of the Platform API host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class ProviderKeyMaintenanceCommandTests
{
    /// <summary>The two switches are recognised and anything else is not.</summary>
    [Fact]
    public void IsRequested_RecognisesOnlyTheTwoSwitches()
    {
        Assert.True(ProviderKeyMaintenanceCommand.IsRequested(new[] { "--provider-key-kek-counts" }));
        Assert.True(ProviderKeyMaintenanceCommand.IsRequested(new[] { "--urls", "x", "--rotate-provider-keys" }));
        Assert.False(ProviderKeyMaintenanceCommand.IsRequested(new[] { "--urls", "http://127.0.0.1:1" }));
        Assert.False(ProviderKeyMaintenanceCommand.IsRequested(Array.Empty<string>()));
    }

    /// <summary>The counts mode reads the key tables through the host's own services and exits 0.</summary>
    [Fact]
    public async Task CountsMode_ExitsZero()
    {
        using var host = new PlatformHostFactory(backgroundServices: false);

        var exit = await ProviderKeyMaintenanceCommand.RunAsync(host.Services, new[] { ProviderKeyMaintenanceCommand.CountsSwitch });

        Assert.Equal(0, exit);
    }

    /// <summary>A malformed --max-rows exits 2 before anything runs.</summary>
    [Fact]
    public async Task RotateMode_BadMaxRows_ExitsTwo()
    {
        using var host = new PlatformHostFactory(backgroundServices: false);

        var exit = await ProviderKeyMaintenanceCommand.RunAsync(host.Services, new[] { ProviderKeyMaintenanceCommand.RotateSwitch, "--max-rows=0" });

        Assert.Equal(2, exit);
    }

}
