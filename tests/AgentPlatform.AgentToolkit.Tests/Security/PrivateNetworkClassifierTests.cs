// File: PrivateNetworkClassifierTests.cs
// Exhaustive, network-free tests of the pure IP-classification logic behind the SSRF defense -
// every well-known private/loopback/link-local/reserved range plus a handful of known-public
// addresses, so this table can be extended the moment a new reserved range needs covering
// without ever depending on live DNS resolution.

using System.Net;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Security;

/// <summary>Exhaustive, network-free tests of the pure IP-range classification behind the SSRF defense.</summary>
public sealed class PrivateNetworkClassifierTests
{
    /// <summary>Every well-known private, loopback, link-local, CGNAT, documentation, multicast, and reserved address must classify as disallowed.</summary>
    [Theory]
    [InlineData("127.0.0.1")]          // loopback
    [InlineData("127.55.1.2")]         // loopback range
    [InlineData("10.0.0.1")]           // RFC 1918
    [InlineData("172.16.0.1")]         // RFC 1918
    [InlineData("172.31.255.255")]     // RFC 1918 upper bound
    [InlineData("192.168.1.1")]        // RFC 1918
    [InlineData("169.254.1.1")]        // link-local
    [InlineData("100.64.0.1")]         // carrier-grade NAT
    [InlineData("0.0.0.0")]            // "this network" / unspecified
    [InlineData("192.0.2.1")]          // TEST-NET-1
    [InlineData("198.18.0.1")]         // benchmarking
    [InlineData("198.51.100.1")]       // TEST-NET-2
    [InlineData("203.0.113.1")]        // TEST-NET-3
    [InlineData("224.0.0.1")]          // multicast
    [InlineData("255.255.255.255")]    // broadcast
    [InlineData("::1")]                // IPv6 loopback
    [InlineData("::")]                 // IPv6 unspecified
    [InlineData("fe80::1")]            // IPv6 link-local
    [InlineData("fc00::1")]            // IPv6 unique local
    [InlineData("fd12:3456:789a::1")]  // IPv6 unique local (fd.. subset of fc00::/7)
    [InlineData("::ffff:127.0.0.1")]   // IPv4-mapped IPv6 loopback (must unwrap and still catch)
    [InlineData("::ffff:192.168.1.1")] // IPv4-mapped IPv6 private (must unwrap and still catch)
    public void IsPrivateOrReserved_KnownDisallowedAddresses_ReturnsTrue(string address)
    {
        Assert.True(PrivateNetworkClassifier.IsPrivateOrReserved(IPAddress.Parse(address)));
    }

    /// <summary>Known public addresses, plus values immediately adjacent to a disallowed range's boundary, must classify as allowed.</summary>
    [Theory]
    [InlineData("8.8.8.8")]            // public (Google DNS)
    [InlineData("1.1.1.1")]            // public (Cloudflare DNS)
    [InlineData("172.15.255.255")]     // just below the RFC 1918 172.16.0.0/12 block
    [InlineData("172.32.0.0")]         // just above the RFC 1918 172.16.0.0/12 block
    [InlineData("11.0.0.1")]           // just outside 10.0.0.0/8
    [InlineData("2001:4860:4860::8888")] // public IPv6 (Google DNS)
    public void IsPrivateOrReserved_KnownPublicAddresses_ReturnsFalse(string address)
    {
        Assert.False(PrivateNetworkClassifier.IsPrivateOrReserved(IPAddress.Parse(address)));
    }
}
