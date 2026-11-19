// File: SourceAddressGroup.cs
// How the Credential Broker groups a remote address for the two jobs that must not be defeated by address rotation (build-connector-credentials, CC-F04):
// coalescing authentication-failure audit rows and rate limiting failed authentications. An IPv4 address is its own group; an IPv6 address is grouped by its
// /64 prefix, because one subscriber or host normally holds a whole /64 and can otherwise present 2^64 "different" sources.

namespace AgentPlatform.CredentialBroker.Application.Services;

using System.Net;
using System.Net.Sockets;

/// <summary>Maps a remote address to its coalescing and rate-limit group.</summary>
public static class SourceAddressGroup
{
    /// <summary>Groups an address: IPv4 as is, IPv6 by its /64 prefix.</summary>
    /// <param name="address">The remote address text, or null.</param>
    /// <returns>"-" for none, the IPv4 text, or "prefix/64" for IPv6; unparsable text is returned clipped to 64 characters.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank is "-". Text that is not an IP address is clipped (it still groups by itself).
    /// 2. An IPv4-mapped IPv6 address is the IPv4 address it wraps.
    /// 3. A real IPv6 address has its low 64 bits cleared and is written with a /64 suffix.
    /// </remarks>
    public static string Of(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return "-";
        }

        if (!IPAddress.TryParse(address, out var ip))
        {
            return address.Length <= 64 ? address : address[..64];
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            return ip.MapToIPv4().ToString();
        }

        if (ip.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return ip.ToString();
        }

        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
