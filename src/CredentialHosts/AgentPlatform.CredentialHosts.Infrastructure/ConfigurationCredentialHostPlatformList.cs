// File: ConfigurationCredentialHostPlatformList.cs
// The platform network lists an allowed-host entry is checked against when it is ADDED and again when it is APPROVED (threat model connection-wizard.md section 5.1.3):
// fast, honest feedback that no credential could ever be sent to an entry the platform's own egress policy would refuse. The network policies at connect time stay
// authoritative; this class never widens anything.
//   HttpApi, Browser   host must be on AgentToolkit:AllowedHosts (exact name, or a leading-dot entry as a subdomain suffix); a WILDCARD entry "*.suffix" needs the leading-dot
//                      entry ".suffix" on that list; the port must be in Connectors:AllowedPorts (default 443).
//   Relational         server must be on RelationalEngine:AllowedServers (a name, or an IP literal that is that name or inside a listed CIDR range); the port must be in
//                      RelationalEngine:AllowedPorts (default 1433); a platform endpoint (RelationalEngine:PlatformEndpoints, host or host:port) is never allowed.
//   Mailbox            (build-email-intake EI-C07) server on EmailIntake:AllowedServers (name, IP literal or CIDR), port in EmailIntake:AllowedPorts (default 993 and 143), or
//                      one of the two fixed Graph hosts on 443 (graph.microsoft.com, login.microsoftonline.com); never a wildcard.
// Pure configuration reads: no network, no DNS.

using System.Net;
using System.Net.Sockets;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Checks list entries against the platform's configured network lists.</summary>
public sealed class ConfigurationCredentialHostPlatformList : ICredentialHostPlatformList
{
    private readonly IConfiguration _configuration;

    /// <summary>Creates the check.</summary>
    /// <param name="configuration">The host configuration, read at each check so a change takes effect without a restart.</param>
    public ConfigurationCredentialHostPlatformList(IConfiguration configuration) => _configuration = configuration;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. HttpApi and Browser: port in Connectors:AllowedPorts (default 443); host (or the wildcard's leading-dot suffix) on AgentToolkit:AllowedHosts.
    /// 2. Relational: port in RelationalEngine:AllowedPorts (default 1433); not a platform endpoint; name on AllowedServers, or an IP literal on the list or inside a listed range.
    /// 3. Mailbox: never a wildcard; the Graph hosts on 443; otherwise port in EmailIntake:AllowedPorts (default 993, 143) and server on EmailIntake:AllowedServers (or inside a range).
    /// 4. Any other target type is refused.
    /// </remarks>
    public bool Allows(string targetType, CredentialHostPattern pattern)
    {
        switch (targetType)
        {
            case CredentialHostNormalizer.HttpApiTargetType:
            case CredentialHostNormalizer.BrowserTargetType:
                var ports = _configuration.GetSection("Connectors:AllowedPorts").Get<int[]>() is { Length: > 0 } configured ? configured : new[] { 443 };
                if (!ports.Contains(pattern.Port))
                {
                    return false;
                }

                var hosts = _configuration.GetSection("AgentToolkit:AllowedHosts").Get<string[]>() ?? Array.Empty<string>();
                return pattern.IsWildcard
                    ? hosts.Any(e => string.Equals(e, pattern.Name[1..], StringComparison.OrdinalIgnoreCase)) // "*.example.com" needs ".example.com"
                    : hosts.Any(e => e.StartsWith('.')
                        ? pattern.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(e, pattern.Name, StringComparison.OrdinalIgnoreCase));

            case CredentialHostNormalizer.RelationalTargetType:
                var dbPorts = _configuration.GetSection("RelationalEngine:AllowedPorts").Get<int[]>() is { Length: > 0 } db ? db : new[] { 1433 };
                if (pattern.IsWildcard || !dbPorts.Contains(pattern.Port) || IsPlatformEndpoint(pattern))
                {
                    return false;
                }

                var servers = (_configuration.GetSection("RelationalEngine:AllowedServers").Get<string[]>() ?? Array.Empty<string>())
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray();
                if (servers.Any(s => string.Equals(s, pattern.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                return IPAddress.TryParse(pattern.Name, out var address) && servers.Any(s => InCidr(address, s));

            case CredentialHostNormalizer.MailboxTargetType:
                if (pattern.IsWildcard)
                {
                    return false;
                }

                if (pattern.Port == 443 && (string.Equals(pattern.Name, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase) || string.Equals(pattern.Name, "login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                var mailPorts = _configuration.GetSection("EmailIntake:AllowedPorts").Get<int[]>() is { Length: > 0 } mp ? mp : new[] { 993, 143 };
                var mailServers = (_configuration.GetSection("EmailIntake:AllowedServers").Get<string[]>() ?? Array.Empty<string>())
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToArray();
                if (!mailPorts.Contains(pattern.Port))
                {
                    return false;
                }

                return mailServers.Any(s => string.Equals(s, pattern.Name, StringComparison.OrdinalIgnoreCase))
                    || (IPAddress.TryParse(pattern.Name, out var mailAddress) && mailServers.Any(s => InCidr(mailAddress, s)));

            default:
                return false;
        }
    }

    /// <summary>True when the pattern is one of the platform's own database endpoints (never allowed whatever the list says).</summary>
    /// <param name="pattern">The pattern.</param>
    /// <returns>True for a platform endpoint.</returns>
    private bool IsPlatformEndpoint(CredentialHostPattern pattern)
    {
        foreach (var endpoint in _configuration.GetSection("RelationalEngine:PlatformEndpoints").Get<string[]>() ?? Array.Empty<string>())
        {
            var text = endpoint.Trim();
            var colon = text.LastIndexOf(':');
            if (colon > 0 && text.IndexOf(':') == colon && int.TryParse(text[(colon + 1)..], out var port))
            {
                if (port == pattern.Port && string.Equals(text[..colon], pattern.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(text, pattern.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when <paramref name="address"/> lies inside the CIDR range text (<c>10.0.0.0/8</c>); false for text that is not a CIDR range.</summary>
    /// <param name="address">The IP literal.</param>
    /// <param name="cidr">The configured entry.</param>
    /// <returns>True when inside the range.</returns>
    private static bool InCidr(IPAddress address, string cidr)
    {
        var slash = cidr.IndexOf('/');
        if (slash <= 0 || !IPAddress.TryParse(cidr[..slash], out var network) || !int.TryParse(cidr[(slash + 1)..], out var prefix)
            || network.AddressFamily != address.AddressFamily || prefix < 0 || prefix > (address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128))
        {
            return false;
        }

        var a = address.GetAddressBytes();
        var n = network.GetAddressBytes();
        for (var bit = 0; bit < prefix; bit++)
        {
            var mask = 0x80 >> (bit % 8);
            if ((a[bit / 8] & mask) != (n[bit / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }
}
