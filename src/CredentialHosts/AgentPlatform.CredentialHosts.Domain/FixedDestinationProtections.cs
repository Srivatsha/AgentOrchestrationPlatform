// File: FixedDestinationProtections.cs
// The fixed protections of every outbound path, in ONE place (owner decision 2026-11-20; Security Architect decision D3 of build-destination-simplification). HTTP (connector engine and
// connection tests), SQL (relational engine), mailbox (IMAP) and the browser engine all call these pure rules, so the four paths cannot drift. There is NO configuration and NO off
// switch: no setting, environment variable or list changes any answer here. The only input besides the address is the host environment NAME, which comes from IHostEnvironment (never a setting).
//
// The fixed rules:
//   * Always refused, in every environment: cloud metadata and link-local addresses (169.254.0.0/16, fe80::/10, fd00:ec2::254, 100.100.100.200, 168.63.129.16, 192.0.0.192), the unspecified
//     addresses (0.0.0.0/8, ::), multicast (224.0.0.0/4, ff00::/8), reserved and broadcast (240.0.0.0/4 incl. 255.255.255.255), and the well-known metadata host names.
//   * Loopback (127.0.0.0/8, ::1, localhost names): allowed ONLY when the environment name is exactly "Development" (ordinal, case-sensitive); refused in every other environment.
//   * Private and intranet addresses (RFC 1918, unique local, carrier-grade NAT, single-label names) are ALLOWED: enterprises connect to internal servers; network egress is the enterprise network's job.
//   * An IPv4 address carried inside an IPv6 form (IPv4-mapped, IPv4-compatible, IPv4-translated ::ffff:0:0/96, NAT64 64:ff9b::/96, local-use NAT64 64:ff9b:1::/48 in every RFC 6052
//     layout, 6to4 2002::/16) is judged as that IPv4 address, so no encoding smuggles a refused address past the rules (SE-D06: for local-use NAT64 every candidate embedding is judged
//     and one refused candidate refuses the address).
// The platform's own endpoints are refused by <see cref="PlatformEndpointSet"/>. Pure: no I/O, no DNS (the engine resolves and passes every resolved address in).

using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>The fixed, configuration-free protections shared by every outbound path.</summary>
public static class FixedDestinationProtections
{
    /// <summary>The only environment name in which loopback is allowed.</summary>
    public const string DevelopmentEnvironment = "Development";

    /// <summary>The stable code of a refused address or host name (cloud metadata, link-local, unspecified, multicast, broadcast, or loopback outside Development).</summary>
    public const string AddressNotAllowed = "ADDRESS_NOT_ALLOWED";

    /// <summary>The stable code of a refused platform endpoint.</summary>
    public const string PlatformEndpoint = "PLATFORM_ENDPOINT";

    private static readonly string[] LoopbackNames = { "localhost", "localhost.localdomain", "ip6-localhost", "ip6-loopback" };

    private static readonly string[] MetadataNames = { "metadata.google.internal", "metadata.goog", "instance-data", "instance-data.ec2.internal", "metadata", "metadata.azure.com" };

    private static readonly IPAddress Ec2V6Metadata = IPAddress.Parse("fd00:ec2::254");

    /// <summary>True when the environment name is exactly Development (ordinal, case-sensitive).</summary>
    /// <param name="environmentName">The host environment name from IHostEnvironment.</param>
    /// <returns>True only for "Development".</returns>
    public static bool IsDevelopment(string? environmentName) => string.Equals(environmentName, DevelopmentEnvironment, StringComparison.Ordinal);

    /// <summary>True for the loopback host names (localhost and the usual aliases), case-insensitive, one trailing dot ignored.</summary>
    /// <param name="host">The host name.</param>
    /// <returns>True for a loopback name.</returns>
    public static bool IsLoopbackName(string? host) =>
        host is not null && LoopbackNames.Contains(host.TrimEnd('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>True for a well-known cloud metadata host name.</summary>
    /// <param name="host">The host name.</param>
    /// <returns>True for a metadata name.</returns>
    public static bool IsMetadataName(string? host) =>
        host is not null && MetadataNames.Contains(host.TrimEnd('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the address (after unwrapping an embedded IPv4) is a loopback address.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True for 127.0.0.0/8 and ::1.</returns>
    public static bool IsLoopbackAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return UnwrapAll(address).Any(IPAddress.IsLoopback);
    }

    /// <summary>True when the address must never be connected to, in any environment.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True for metadata, link-local, unspecified, multicast, broadcast and reserved addresses (embedded IPv4 judged as IPv4).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Unwrap an IPv4 carried in an IPv6 form (mapped, compatible, translated, NAT64, local-use NAT64, 6to4) and judge it as IPv4; when several embeddings are possible, any refused one refuses.
    /// 2. IPv4: 0.0.0.0/8, 169.254.0.0/16, 224.0.0.0/4 and 240.0.0.0/4 (multicast, reserved, broadcast), and the single metadata addresses 100.100.100.200, 168.63.129.16, 192.0.0.192.
    /// 3. IPv6: unspecified, fe80::/10, ff00::/8 and fd00:ec2::254. Any other address family is refused (fail closed).
    /// </remarks>
    public static bool IsAlwaysRefusedAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return UnwrapAll(address).Any(IsAlwaysRefusedUnwrapped);
    }

    /// <summary>The always-refused test of one already-unwrapped address.</summary>
    /// <param name="address">The address (an embedded IPv4 already extracted).</param>
    /// <returns>True when refused.</returns>
    private static bool IsAlwaysRefusedUnwrapped(IPAddress address)
    {
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return b[0] == 0
                || (b[0] == 169 && b[1] == 254)
                || b[0] >= 224
                || (b[0] == 100 && b[1] == 100 && b[2] == 100 && b[3] == 200)
                || (b[0] == 168 && b[1] == 63 && b[2] == 129 && b[3] == 16)
                || (b[0] == 192 && b[1] == 0 && b[2] == 0 && b[3] == 192);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return b.All(x => x == 0)
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80)
                || b[0] == 0xFF
                || address.Equals(Ec2V6Metadata);
        }

        return true;
    }

    /// <summary>Checks one resolved or literal address against the fixed rules.</summary>
    /// <param name="address">The address.</param>
    /// <param name="isDevelopment">True when the host environment name is exactly Development.</param>
    /// <returns>Null when acceptable, else <see cref="AddressNotAllowed"/>.</returns>
    /// <remarks>Steps: an always-refused address is refused; a loopback address is acceptable only in Development; everything else (private, intranet, public) is acceptable.</remarks>
    public static string? CheckAddress(IPAddress address, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (IsAlwaysRefusedAddress(address))
        {
            return AddressNotAllowed;
        }

        return IsLoopbackAddress(address) && !isDevelopment ? AddressNotAllowed : null;
    }

    /// <summary>Checks a host NAME (before DNS) against the fixed rules; an IP literal is judged as an address.</summary>
    /// <param name="host">The host name or IP literal text (no brackets, no port).</param>
    /// <param name="isDevelopment">True when the host environment name is exactly Development.</param>
    /// <returns>Null when acceptable, else <see cref="AddressNotAllowed"/>.</returns>
    /// <remarks>Steps: an IP literal goes to <see cref="CheckAddress"/>; a metadata name is refused; a loopback name is refused outside Development; any other name is acceptable here (its addresses are judged after resolution).</remarks>
    public static string? CheckHostName(string? host, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return AddressNotAllowed;
        }

        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            return CheckAddress(literal, isDevelopment);
        }

        if (IsMetadataName(host))
        {
            return AddressNotAllowed;
        }

        return IsLoopbackName(host) && !isDevelopment ? AddressNotAllowed : null;
    }

    /// <summary>Checks every address a host name resolved to: one bad answer refuses the whole host, so a rebinding answer set cannot hide a refused address among good ones.</summary>
    /// <param name="resolved">Every address the single resolution returned; an empty list is refused.</param>
    /// <param name="isDevelopment">True when the host environment name is exactly Development.</param>
    /// <returns>Null when every address passes, else <see cref="AddressNotAllowed"/>.</returns>
    public static string? CheckResolved(IReadOnlyList<IPAddress> resolved, bool isDevelopment)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        if (resolved.Count == 0)
        {
            return AddressNotAllowed;
        }

        foreach (var address in resolved)
        {
            var problem = CheckAddress(address, isDevelopment);
            if (problem is not null)
            {
                return problem;
            }
        }

        return null;
    }

    /// <summary>Returns the IPv4 address carried inside an IPv6 form, or the address itself.</summary>
    /// <param name="address">The address.</param>
    /// <returns>
    /// An IPv4 address for IPv4-mapped, IPv4-compatible (::/96 other than :: and ::1), IPv4-translated (::ffff:0:0/96), NAT64 (64:ff9b::/96), local-use NAT64 (64:ff9b:1::/48, the
    /// last 32 bits; see <see cref="UnwrapAll"/> for its other layouts) and 6to4 (2002::/16) forms; otherwise the input.
    /// </returns>
    public static IPAddress Unwrap(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        var b = address.GetAddressBytes();
        var leadingZero = b.Take(12).All(x => x == 0);
        var isUnspecifiedOrLoopback = b.Take(15).All(x => x == 0) && b[15] is 0 or 1;
        if (leadingZero && !isUnspecifiedOrLoopback)
        {
            return new IPAddress(b[12..16]);
        }

        if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4..12].All(x => x == 0))
        {
            return new IPAddress(b[12..16]);
        }

        // SE-D06: IPv4-translated ::ffff:0:a.b.c.d (RFC 2765 / SIIT).
        if (b[0..8].All(x => x == 0) && b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
        {
            return new IPAddress(b[12..16]);
        }

        // SE-D06: local-use NAT64 64:ff9b:1::/48 (RFC 8215); the most specific layout here, every possible layout in UnwrapAll.
        if (IsLocalUseNat64(b))
        {
            return LocalUseNat64Candidates(b)[0];
        }

        if (b[0] == 0x20 && b[1] == 0x02)
        {
            return new IPAddress(b[2..6]);
        }

        return address;
    }

    /// <summary>Every IPv4 address an IPv6 form may carry (or the address itself): <see cref="Unwrap"/>'s answer, plus, for local-use NAT64 (64:ff9b:1::/48), every RFC 6052 layout it may use.</summary>
    /// <param name="address">The address.</param>
    /// <returns>The candidates; a caller refuses the address when any candidate is refused (SE-D06, fail closed).</returns>
    public static IReadOnlyList<IPAddress> UnwrapAll(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
        {
            return new[] { Unwrap(address) };
        }

        var b = address.GetAddressBytes();
        return IsLocalUseNat64(b) ? LocalUseNat64Candidates(b) : new[] { Unwrap(address) };
    }

    /// <summary>The IPv4 candidates of a local-use NAT64 address (the operator's prefix length inside 64:ff9b:1::/48 is unknown, so every layout whose suffix is zero is a candidate).</summary>
    /// <param name="b">The 16 address bytes.</param>
    /// <returns>At least one candidate.</returns>
    /// <remarks>
    /// Steps (RFC 6052 section 2.2; byte 8 is the reserved u octet): the /96 layout (bytes 12 to 15) when those bytes are not all zero; the /64 layout (bytes 9 to 12) when bytes 13 to 15
    /// are zero; the /56 layout (7, 9, 10, 11) when bytes 12 to 15 are zero; the /48 layout (6, 7, 9, 10) when bytes 11 to 15 are zero. A layout whose suffix is not zero cannot be the one
    /// used, so it is not a candidate (a public /96 address is never refused because of an impossible layout).
    /// </remarks>
    private static IReadOnlyList<IPAddress> LocalUseNat64Candidates(byte[] b)
    {
        var candidates = new List<IPAddress>(4);
        if (!b[12..16].All(x => x == 0))
        {
            candidates.Add(new IPAddress(b[12..16]));
        }

        if (b[13..16].All(x => x == 0))
        {
            candidates.Add(new IPAddress(b[9..13]));
        }

        if (b[12..16].All(x => x == 0))
        {
            candidates.Add(new IPAddress(new[] { b[7], b[9], b[10], b[11] }));
        }

        if (b[11..16].All(x => x == 0))
        {
            candidates.Add(new IPAddress(new[] { b[6], b[7], b[9], b[10] }));
        }

        return candidates;
    }

    /// <summary>True for the local-use NAT64 prefix 64:ff9b:1::/48.</summary>
    /// <param name="b">The 16 address bytes.</param>
    /// <returns>True when the first 48 bits are 0064:ff9b:0001.</returns>
    private static bool IsLocalUseNat64(byte[] b) => b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01;
}
