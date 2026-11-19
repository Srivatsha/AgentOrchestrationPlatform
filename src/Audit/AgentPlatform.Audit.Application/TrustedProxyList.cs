// File: TrustedProxyList.cs
// Decides whether an X-Forwarded-For header may be believed. The header is attacker-controlled unless the immediate peer is a reverse proxy the operator
// configured (Audit:TrustedProxies, IP addresses and CIDR ranges). From an untrusted peer the header is ignored completely. From a trusted peer the
// chain is walked from the RIGHT (the hop the nearest trusted proxy appended is the most believable): trusted hops are skipped and the first untrusted
// hop is the client. Every hop must parse as an IP address; an unparsable hop ends the walk with no answer.

using System.Net;

namespace AgentPlatform.Audit.Application;

/// <summary>The configured trusted proxies.</summary>
public sealed class TrustedProxyList
{
    private readonly List<(IPAddress Network, int PrefixLength)> _entries = new();

    /// <summary>Parses the configured entries.</summary>
    /// <param name="entries">IP addresses ("10.0.0.5") and CIDR ranges ("10.0.0.0/24", "fd00::/8"); blank entries are ignored.</param>
    /// <exception cref="InvalidOperationException">An entry is not an address or a CIDR range.</exception>
    public TrustedProxyList(IEnumerable<string>? entries)
    {
        foreach (var raw in entries ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var text = raw.Trim();
            var slash = text.IndexOf('/');
            var addressText = slash < 0 ? text : text[..slash];
            if (!IPAddress.TryParse(addressText, out var address))
            {
                throw new InvalidOperationException("Audit:TrustedProxies holds an entry that is not an IP address or CIDR range.");
            }

            var max = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
            var prefix = max;
            if (slash >= 0 && (!int.TryParse(text[(slash + 1)..], out prefix) || prefix < 0 || prefix > max))
            {
                throw new InvalidOperationException("Audit:TrustedProxies holds a CIDR range with an invalid prefix length.");
            }

            _entries.Add((address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address, address.IsIPv4MappedToIPv6 ? Math.Max(0, prefix - 96) : prefix));
        }
    }

    /// <summary>Gets whether any proxy is configured.</summary>
    public bool Any => _entries.Count > 0;

    /// <summary>Tells whether an address is a configured trusted proxy.</summary>
    /// <param name="address">The address (IPv4-mapped IPv6 is unmapped first).</param>
    /// <returns>True when it equals a configured address or lies in a configured range.</returns>
    public bool IsTrusted(IPAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var candidate = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return _entries.Any(e => e.Network.AddressFamily == candidate.AddressFamily && Matches(e.Network, e.PrefixLength, candidate));
    }

    /// <summary>Resolves the client address a trusted proxy reported.</summary>
    /// <param name="peer">The address of the immediate connection.</param>
    /// <param name="forwardedForHeader">The raw X-Forwarded-For header value(s), comma separated.</param>
    /// <returns>The right-most untrusted hop, or null when the peer is not a trusted proxy, the header is empty or a hop does not parse.</returns>
    /// <remarks>
    /// Steps:
    /// 1. An untrusted peer (or no configured proxy) yields null: the header is ignored.
    /// 2. Split the header on commas, trim, and walk from the right.
    /// 3. Parse each hop as an IP address (anything else yields null); skip hops that are themselves trusted proxies; the first other hop is the answer.
    /// 4. When every hop is a trusted proxy the left-most hop is the answer.
    /// </remarks>
    public string? ResolveForwardedFor(IPAddress? peer, string? forwardedForHeader)
    {
        if (!IsTrusted(peer) || string.IsNullOrWhiteSpace(forwardedForHeader))
        {
            return null;
        }

        var hops = forwardedForHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IPAddress? leftMost = null;
        for (var i = hops.Length - 1; i >= 0; i--)
        {
            if (!IPAddress.TryParse(hops[i], out var hop))
            {
                return null;
            }

            leftMost = hop;
            if (!IsTrusted(hop))
            {
                return Format(hop);
            }
        }

        return leftMost is null ? null : Format(leftMost);
    }

    private static string Format(IPAddress address) => (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    private static bool Matches(IPAddress network, int prefixLength, IPAddress candidate)
    {
        var a = network.GetAddressBytes();
        var b = candidate.GetAddressBytes();
        var fullBytes = prefixLength / 8;
        for (var i = 0; i < fullBytes; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        var remaining = prefixLength % 8;
        if (remaining == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remaining));
        return (a[fullBytes] & mask) == (b[fullBytes] & mask);
    }
}
