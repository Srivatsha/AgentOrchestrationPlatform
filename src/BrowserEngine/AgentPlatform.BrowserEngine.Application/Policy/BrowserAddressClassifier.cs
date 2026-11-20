// File: BrowserAddressClassifier.cs
// The address classification of the browser path (BE-C07, threat T11), a DECORATOR over the platform's shared classifier (the fixed protections, environment-aware: owner decision 2026-11-20). The shared classifier (the host's
// INetworkAddressClassifier, supplied here as a delegate so this layer references nothing outside the engine) handles loopback, RFC 1918, link-local, CGNAT and
// the IPv4 reserved ranges. The browser path adds what that classifier does not refuse (hardening item H1 moves them later):
//   * IPv4-mapped addresses are mapped to IPv4 first and judged as IPv4;
//   * IPv4-compatible ::/96 is refused whole; NAT64 64:ff9b::/96 and 6to4 2002::/16 have their embedded IPv4 judged by the shared classifier; 64:ff9b:1::/48 is refused whole;
//   * Teredo 2001::/32, multicast ff00::/8, site-local fec0::/10, documentation 2001:db8::/32, discard 100::/64 are refused;
//   * IPv4 192.0.0.0/24 and 192.88.99.0/24 are refused.
// Pure: no DNS, no I/O. The proxy refuses a connection when ANY resolved address is classified private or reserved here.

using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>Classifies resolved addresses for the browser's outbound path.</summary>
public sealed class BrowserAddressClassifier
{
    private readonly Func<IPAddress, bool> _shared;

    /// <summary>Creates the classifier over the shared one.</summary>
    /// <param name="sharedIsPrivateOrReserved">The platform's shared classifier (true means refuse). In tests, a classifier that treats the test site's loopback address as public.</param>
    public BrowserAddressClassifier(Func<IPAddress, bool> sharedIsPrivateOrReserved)
    {
        ArgumentNullException.ThrowIfNull(sharedIsPrivateOrReserved);
        _shared = sharedIsPrivateOrReserved;
    }

    /// <summary>Tells whether an address must never be connected to from the browser path.</summary>
    /// <param name="address">A resolved address.</param>
    /// <returns>True for a private, loopback, link-local, reserved or embedded-private address.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Map an IPv4-mapped IPv6 address to IPv4 so one rule set applies.
    /// 2. IPv4: the shared classifier, then the two extra reserved blocks.
    /// 3. IPv6: refuse the blocks listed in the file header; for NAT64 and 6to4 judge the embedded IPv4; then the shared classifier on the IPv6 address itself.
    /// 4. Any other address family is refused (fail closed).
    /// </remarks>
    public bool IsPrivateOrReserved(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        // Loopback is the shared (environment-aware) classifier's call: allowed only in Development (fixed protection), whatever the IPv6 block rules below say about ::1.
        if (CredentialHosts.Domain.FixedDestinationProtections.IsLoopbackAddress(address))
        {
            return _shared(address);
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return IsReservedV4(address);
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return true;
        }

        var b = address.GetAddressBytes();
        if (b[0] == 0xFF)
        {
            return true; // multicast ff00::/8
        }

        if (b[0] == 0xFE && (b[1] & 0xC0) == 0xC0)
        {
            return true; // site-local fec0::/10
        }

        if (b.Take(12).All(x => x == 0))
        {
            return true; // ::/96: unspecified, loopback and IPv4-compatible
        }

        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)
        {
            if (b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
            {
                return IsReservedV4(new IPAddress(b[12..16])); // NAT64 64:ff9b::/96
            }

            if (b[4] == 0x00 && b[5] == 0x01)
            {
                return true; // 64:ff9b:1::/48 local-use NAT64
            }
        }

        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return IsReservedV4(new IPAddress(b[2..6])); // 6to4 2002::/16
        }

        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)
        {
            return true; // Teredo 2001::/32
        }

        if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)
        {
            return true; // documentation 2001:db8::/32
        }

        if (b[0] == 0x01 && b[1] == 0x00 && b.Skip(2).Take(6).All(x => x == 0))
        {
            return true; // discard 100::/64
        }

        return _shared(address);
    }

    /// <summary>Judges an IPv4 address: the shared classifier plus the extra reserved /24 blocks.</summary>
    private bool IsReservedV4(IPAddress v4)
    {
        var b = v4.GetAddressBytes();
        if (b[0] == 192 && b[1] == 0 && b[2] == 0)
        {
            return true; // 192.0.0.0/24 IETF protocol assignments
        }

        if (b[0] == 192 && b[1] == 88 && b[2] == 99)
        {
            return true; // 192.88.99.0/24 6to4 relay anycast
        }

        return _shared(v4);
    }
}
