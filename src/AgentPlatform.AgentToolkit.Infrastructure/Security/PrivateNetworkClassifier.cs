// File: PrivateNetworkClassifier.cs
// Pure IP-range classification for the SSRF defense (OutboundUrlAllowlistPolicy.cs). Kept as its
// own, dependency-free static class so it can be unit-tested exhaustively against a fixed table
// of known addresses without any DNS/network I/O in the test - the actual DNS resolution lives
// in OutboundUrlAllowlistPolicy, which calls this classifier once it has a concrete IP to judge.
// Internal, not public: this is an implementation detail of the allowlist policy, not part of
// this component's public contract surface.

using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>Classifies whether an IP address falls in a private, loopback, link-local, or otherwise reserved range that must never be an allowed SSRF target.</summary>
internal static class PrivateNetworkClassifier
{
    /// <summary>
    /// Determines whether <paramref name="address"/> is a private/loopback/link-local/reserved
    /// address that must be rejected as an outbound connector target regardless of any host
    /// allowlist match — a hostname allowlist controls *which name* may be called, this check
    /// controls *which network* the name is actually allowed to resolve into.
    /// </summary>
    /// <param name="address">The resolved IP address to classify.</param>
    /// <returns><c>true</c> if the address must never be used as an outbound target.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Unwrap an IPv4-mapped IPv6 address (e.g. "::ffff:127.0.0.1") to its IPv4 form first —
    ///    otherwise an attacker could smuggle a private IPv4 target past a check that only
    ///    inspects the IPv6 representation.
    /// 2. Check the universal cases both address families share: loopback and "any"/unspecified.
    /// 3. For IPv4, check RFC 1918 private ranges, link-local (169.254.0.0/16), carrier-grade
    ///    NAT (100.64.0.0/10), the documentation/test-net ranges, and multicast/reserved space.
    /// 4. For IPv6, check unique local addresses (fc00::/7) and link-local (fe80::/10).
    /// </remarks>
    public static bool IsPrivateOrReserved(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.None) || address.Equals(IPAddress.IPv6None))
        {
            return true;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPrivateOrReservedIPv4(address),
            AddressFamily.InterNetworkV6 => IsPrivateOrReservedIPv6(address),
            _ => true // an unrecognized address family is never knowingly safe - fail closed.
        };
    }

    /// <summary>Checks an IPv4 address against RFC 1918 private ranges plus the other reserved/CGNAT/multicast ranges an SSRF payload commonly targets.</summary>
    /// <param name="address">An IPv4 address (already confirmed not loopback/any).</param>
    /// <returns><c>true</c> if the address is in a disallowed range.</returns>
    private static bool IsPrivateOrReservedIPv4(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        var first = bytes[0];
        var second = bytes[1];

        if (first == 10) return true;                                   // 10.0.0.0/8
        if (first == 172 && second is >= 16 and <= 31) return true;      // 172.16.0.0/12
        if (first == 192 && second == 168) return true;                 // 192.168.0.0/16
        if (first == 169 && second == 254) return true;                 // 169.254.0.0/16 (link-local)
        if (first == 100 && second is >= 64 and <= 127) return true;     // 100.64.0.0/10 (CGNAT)
        if (first == 0) return true;                                     // 0.0.0.0/8 ("this network")
        if (first == 192 && second == 0 && bytes[2] == 2) return true;   // 192.0.2.0/24 (TEST-NET-1)
        if (first == 198 && second is 18 or 19) return true;             // 198.18.0.0/15 (benchmarking)
        if (first == 198 && second == 51 && bytes[2] == 100) return true; // 198.51.100.0/24 (TEST-NET-2)
        if (first == 203 && second == 0 && bytes[2] == 113) return true; // 203.0.113.0/24 (TEST-NET-3)
        if (first >= 224) return true;                                   // 224.0.0.0/4 multicast + 240.0.0.0/4 reserved + broadcast

        return false;
    }

    /// <summary>Checks an IPv6 address against unique-local and link-local ranges.</summary>
    /// <param name="address">An IPv6 address (already confirmed not loopback/any).</param>
    /// <returns><c>true</c> if the address is in a disallowed range.</returns>
    private static bool IsPrivateOrReservedIPv6(IPAddress address)
    {
        var bytes = address.GetAddressBytes();

        // fc00::/7 - unique local addresses: top 7 bits are 1111 110.
        if ((bytes[0] & 0xFE) == 0xFC) return true;

        // fe80::/10 - link-local: top 10 bits are 1111 1110 10.
        if (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80) return true;

        return false;
    }
}
