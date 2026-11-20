// File: MailboxTargetPolicy.cs
// The operator's mail-server rules (control EI-C07) and the address and certificate-pin decisions shared by both protocols (EI-C06, EI-C08). Pure decisions:
//   * CheckServer: the server must be on EmailIntake:AllowedServers (an exact host name, case-insensitive, or a CIDR range when the server is an IP literal) AND
//     the port on EmailIntake:AllowedPorts; port 143 is accepted only with STARTTLS and 993 only with implicit TLS. This list is required IN ADDITION to the
//     credential scope's allowed hosts (ICredentialHostPolicy), never instead of it; an empty list allows nothing.
//   * IsAddressAllowed: every resolved address must pass the shared private/reserved classifier; a loopback address is accepted only when the host runs in
//     Development with EmailIntake:Development:AllowLoopback (tests against GreenMail on 127.0.0.1).
//   * PinApplies: the Development certificate pin is honoured only when the environment is exactly "Development" AND the connected address is loopback.

using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Operator rules for mail servers.</summary>
public sealed class MailboxTargetPolicy
{
    private readonly EmailIntakeOptions _options;
    private readonly bool _isDevelopment;
    private readonly Func<IPAddress, bool> _isPrivateOrReserved;

    /// <summary>Creates the policy.</summary>
    /// <param name="options">The options.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="isPrivateOrReserved">The shared classifier (CC-27).</param>
    public MailboxTargetPolicy(EmailIntakeOptions options, string environmentName, Func<IPAddress, bool> isPrivateOrReserved)
    {
        _options = options;
        _isDevelopment = string.Equals(environmentName, "Development", StringComparison.Ordinal);
        _isPrivateOrReserved = isPrivateOrReserved;
    }

    /// <summary>The options this policy was built with.</summary>
    public EmailIntakeOptions Options => _options;

    /// <summary>True when the host runs in Development exactly.</summary>
    public bool IsDevelopment => _isDevelopment;

    /// <summary>Checks the server and port against the operator lists.</summary>
    /// <param name="server">The server name or IP literal.</param>
    /// <param name="port">The port.</param>
    /// <param name="security">implicitTls or startTls.</param>
    /// <returns>Null when allowed, else SERVER_NOT_ALLOWED.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Security must be implicitTls (any allowed port except 143) or startTls (any allowed port except 993); anything else is refused.
    /// 2. The port must be on AllowedPorts.
    /// 3. The server must equal an AllowedServers name (case-insensitive, trailing dot ignored) or, for an IP literal, fall in an allowed CIDR range.
    /// </remarks>
    public string? CheckServer(string? server, int port, string? security)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            return MailboxErrorCodes.ServerNotAllowed;
        }

        var securityOk = security switch
        {
            Domain.MailboxSecurityModes.ImplicitTls => port != 143,
            Domain.MailboxSecurityModes.StartTls => port != 993,
            _ => false,
        };
        if (!securityOk || !_options.AllowedPorts.Contains(port))
        {
            return MailboxErrorCodes.ServerNotAllowed;
        }

        var name = server.Trim().TrimEnd('.');
        var isIp = IPAddress.TryParse(name.Trim('[', ']'), out var literal);
        foreach (var entry in _options.AllowedServers)
        {
            var allowed = entry.Trim().TrimEnd('.');
            if (allowed.Length == 0)
            {
                continue;
            }

            if (!isIp && string.Equals(allowed, name, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (isIp && (string.Equals(allowed, literal!.ToString(), StringComparison.OrdinalIgnoreCase) || InCidr(literal!, allowed)))
            {
                return null;
            }
        }

        return MailboxErrorCodes.ServerNotAllowed;
    }

    /// <summary>True when a resolved address may be connected to.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True when public, or loopback in Development with AllowLoopback.</returns>
    public bool IsAddressAllowed(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
        {
            return _isDevelopment && _options.Development.AllowLoopback;
        }

        return !_isPrivateOrReserved(address);
    }

    /// <summary>True when the Development pin may be applied to a connection to <paramref name="connected"/>.</summary>
    /// <param name="connected">The address the socket is connected to.</param>
    /// <returns>True in Development, for loopback only, when a pin is configured.</returns>
    public bool PinApplies(IPAddress connected) =>
        _isDevelopment && IPAddress.IsLoopback(connected) && !string.IsNullOrWhiteSpace(_options.Development.PinnedSpkiSha256);

    /// <summary>True when the address falls in a CIDR range text (a.b.c.d/n or IPv6/n).</summary>
    /// <param name="address">The address.</param>
    /// <param name="cidr">The range text.</param>
    /// <returns>True when inside.</returns>
    internal static bool InCidr(IPAddress address, string cidr)
    {
        var slash = cidr.IndexOf('/');
        if (slash <= 0 || !IPAddress.TryParse(cidr[..slash], out var network) || !int.TryParse(cidr[(slash + 1)..], out var prefix))
        {
            return false;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (network.AddressFamily != address.AddressFamily)
        {
            return false;
        }

        var bits = network.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > bits)
        {
            return false;
        }

        var a = address.GetAddressBytes();
        var n = network.GetAddressBytes();
        for (var i = 0; i < prefix; i++)
        {
            var mask = (byte)(0x80 >> (i % 8));
            if ((a[i / 8] & mask) != (n[i / 8] & mask))
            {
                return false;
            }
        }

        return true;
    }
}
