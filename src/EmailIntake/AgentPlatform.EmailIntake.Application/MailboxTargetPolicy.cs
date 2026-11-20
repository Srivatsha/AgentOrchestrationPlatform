// File: MailboxTargetPolicy.cs
// The mail-server rules (control EI-C07) and the address and certificate-pin decisions shared by both protocols (EI-C06, EI-C08), simplified to the FIXED PROTECTIONS (owner decision
// 2026-11-20; build-destination-simplification). The operator lists EmailIntake:AllowedServers and EmailIntake:AllowedPorts are RETIRED: a host that still carries them logs once that they are
// no longer used. The mailbox login goes only to the destination of the connection revision a second person approved (the credential host policy and the Broker decide that). Pure decisions:
//   * CheckServer: port 143 is accepted only with STARTTLS and 993 only with implicit TLS (no plaintext mode exists); the server must not be a cloud metadata or link-local name or literal, and a
//     loopback server is accepted only in Development (FixedDestinationProtections).
//   * IsAddressAllowed: every resolved address must pass FixedDestinationProtections (metadata, link-local, unspecified, multicast and broadcast always refused; loopback only in Development);
//     private and intranet addresses are allowed.
//   * PinApplies: the Development certificate pin is honoured only when the environment is exactly "Development" AND the connected address is loopback.

using System.Net;
using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.EmailIntake.Application;

/// <summary>Fixed rules for mail servers.</summary>
public sealed class MailboxTargetPolicy
{
    private readonly EmailIntakeOptions _options;
    private readonly bool _isDevelopment;

    /// <summary>Creates the policy.</summary>
    /// <param name="options">The options.</param>
    /// <param name="environmentName">The host environment name (from IHostEnvironment; only exactly "Development" unlocks loopback).</param>
    public MailboxTargetPolicy(EmailIntakeOptions options, string environmentName)
    {
        _options = options;
        _isDevelopment = FixedDestinationProtections.IsDevelopment(environmentName);
    }

    /// <summary>The options this policy was built with.</summary>
    public EmailIntakeOptions Options => _options;

    /// <summary>True when the host runs in Development exactly.</summary>
    public bool IsDevelopment => _isDevelopment;

    /// <summary>Checks the server, port and security mode against the fixed rules.</summary>
    /// <param name="server">The server name or IP literal.</param>
    /// <param name="port">The port.</param>
    /// <param name="security">implicitTls or startTls.</param>
    /// <returns>Null when acceptable, else SERVER_NOT_ALLOWED.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Security must be implicitTls (any port except 143) or startTls (any port except 993); anything else is refused. The port must be 1 to 65535.
    /// 2. The server name or literal must pass the fixed name-level protections (no metadata or link-local, loopback only in Development). There is no list.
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
        if (!securityOk || port is < 1 or > 65535)
        {
            return MailboxErrorCodes.ServerNotAllowed;
        }

        return FixedDestinationProtections.CheckHostName(server.Trim().TrimEnd('.'), _isDevelopment) is null ? null : MailboxErrorCodes.ServerNotAllowed;
    }

    /// <summary>True when a resolved address may be connected to.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True unless the fixed protections refuse it (metadata, link-local, unspecified, multicast, broadcast, or loopback outside Development).</returns>
    public bool IsAddressAllowed(IPAddress address) => FixedDestinationProtections.CheckAddress(address, _isDevelopment) is null;

    /// <summary>True when the Development pin may be applied to a connection to <paramref name="connected"/>.</summary>
    /// <param name="connected">The address the socket is connected to.</param>
    /// <returns>True in Development, for loopback only, when a pin is configured.</returns>
    public bool PinApplies(IPAddress connected) =>
        _isDevelopment && IPAddress.IsLoopback(connected) && !string.IsNullOrWhiteSpace(_options.Development.PinnedSpkiSha256);
}
