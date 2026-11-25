// File: PlatformEndpointAddressRefresherTests.cs
// SE-D05: the refresher that keeps the platform endpoint set's ADDRESS snapshot current. With a fake resolver and fake interface addresses it proves: a name's answers are published with the
// name's port (or every port); a wildcard listen port adds the host's own interface addresses on that port; a failed lookup keeps the name's previous answers; the IP-literal endpoints never leave.

using System.Net;
using System.Net.Sockets;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The platform endpoint address refresher.</summary>
public sealed class PlatformEndpointAddressRefresherTests
{
    /// <summary>Names resolve to their port; wildcard listen ports add the host's own addresses; an IP-literal endpoint stays.</summary>
    [Fact]
    public async Task Refresh_PublishesNamesAndOwnInterfaceAddresses()
    {
        var set = new PlatformEndpointSet(new[] { "api.corp.example:5000", "db.corp.example", "10.9.9.9:8443" }, new[] { 5055 });
        var refresher = new PlatformEndpointAddressRefresher(
            set,
            NullLogger<PlatformEndpointAddressRefresher>.Instance,
            (host, _) => Task.FromResult(host == "api.corp.example" ? new[] { IPAddress.Parse("10.1.1.1") } : new[] { IPAddress.Parse("10.2.2.2") }),
            () => new[] { IPAddress.Parse("192.168.7.7") });

        await refresher.RefreshOnceAsync(CancellationToken.None);

        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 5000));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 443));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.2.2.2"), 1433));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("192.168.7.7"), 5055));
        Assert.False(set.IsPlatformAddress(IPAddress.Parse("192.168.7.7"), 5056));
        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.9.9.9"), 8443));
    }

    /// <summary>A lookup that fails later keeps the name's previous answers (the snapshot never silently loses a platform address).</summary>
    [Fact]
    public async Task FailedLookup_KeepsThePreviousAnswers()
    {
        var set = new PlatformEndpointSet(new[] { "api.corp.example:5000" });
        var fail = false;
        var refresher = new PlatformEndpointAddressRefresher(
            set,
            NullLogger<PlatformEndpointAddressRefresher>.Instance,
            (_, _) => fail ? throw new SocketException((int)SocketError.HostNotFound) : Task.FromResult(new[] { IPAddress.Parse("10.1.1.1") }),
            Array.Empty<IPAddress>);

        await refresher.RefreshOnceAsync(CancellationToken.None);
        fail = true;
        await refresher.RefreshOnceAsync(CancellationToken.None);

        Assert.True(set.IsPlatformAddress(IPAddress.Parse("10.1.1.1"), 5000));
    }
}
