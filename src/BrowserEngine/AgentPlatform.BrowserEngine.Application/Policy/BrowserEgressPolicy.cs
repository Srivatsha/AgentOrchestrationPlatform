// File: BrowserEgressPolicy.cs
// The pure per-request outbound decision of a browser session (BE-C05), simplified to the FIXED PROTECTIONS (owner decision 2026-11-20; build-destination-simplification): the connection's
// outbound host list and the operator's AgentToolkit:AllowedHosts list are RETIRED (a host that still carries the key logs once that it is no longer used). It is applied by the per-session
// egress proxy to EVERY CONNECT and EVERY absolute-form request (so every redirect hop, frame, subresource, worker, WebSocket, popup and download is checked), and by the route layer as a second
// layer (no DNS here). A request is allowed only when ALL of these hold:
//   * the scheme is https or wss; http and ws only when the environment is exactly Development or Test;
//   * the port is in the engine's allowed ports (default 443);
//   * the host normalises (IP shorthand and IDNA are refused, BE-C08), is not a cloud metadata or link-local name or literal, is a loopback name or literal only in Development, and is not one of
//     the platform's own endpoints. Private and intranet names and addresses are allowed; the proxy judges every RESOLVED address again at connect time (DNS rebinding).
// The secure-text rule (a secret is typed only on the connection's own start origin) is separate and unchanged. Refusals carry a fixed reason code only; nothing here sees a path, a query or a header.

using System.Net;
using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>The outcome of one egress decision.</summary>
/// <param name="Allowed">True when the request may go out.</param>
/// <param name="Reason">A fixed reason code when refused (SCHEME, PORT, HOST_INVALID, IP_LITERAL, HOST_NOT_ALLOWED, PLATFORM_ENDPOINT), else null.</param>
/// <param name="Host">The normalised host (a name, or the canonical address text) used for coalesced logs; empty when invalid.</param>
public sealed record BrowserEgressDecision(bool Allowed, string? Reason, string Host)
{
    /// <summary>Builds an allow.</summary>
    /// <param name="host">The normalised host.</param>
    /// <returns>The decision.</returns>
    public static BrowserEgressDecision Allow(string host) => new(true, null, host);

    /// <summary>Builds a refusal.</summary>
    /// <param name="reason">The reason code.</param>
    /// <param name="host">The normalised host, or empty.</param>
    /// <returns>The decision.</returns>
    public static BrowserEgressDecision Refuse(string reason, string host) => new(false, reason, host);
}

/// <summary>The outbound decision of one session.</summary>
public sealed class BrowserEgressPolicy
{
    private readonly HashSet<int> _ports;
    private readonly bool _allowPlainHttp;
    private readonly bool _isDevelopment;
    private readonly PlatformEndpointSet _platformEndpoints;

    /// <summary>Creates the policy.</summary>
    /// <param name="allowedPorts">The destination ports a page may reach.</param>
    /// <param name="allowPlainHttp">True only in Development and Test.</param>
    /// <param name="isDevelopment">True only when the host environment is exactly Development (loopback is then allowed).</param>
    /// <param name="platformEndpoints">The platform's own endpoints, which a page may never reach (null means none known).</param>
    public BrowserEgressPolicy(IEnumerable<int> allowedPorts, bool allowPlainHttp, bool isDevelopment, PlatformEndpointSet? platformEndpoints = null)
    {
        _ports = new HashSet<int>(allowedPorts);
        _allowPlainHttp = allowPlainHttp;
        _isDevelopment = isDevelopment;
        _platformEndpoints = platformEndpoints ?? PlatformEndpointSet.Empty;
    }

    /// <summary>True when plain http and ws are allowed by the environment.</summary>
    public bool AllowsPlainHttp => _allowPlainHttp;

    /// <summary>Decides one request.</summary>
    /// <param name="scheme">The scheme: http, https, ws or wss (case-insensitive). A CONNECT target is judged as https.</param>
    /// <param name="host">The host exactly as the request named it.</param>
    /// <param name="port">The destination port.</param>
    /// <returns>The decision.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scheme: https and wss always; http and ws only when plain http is allowed; anything else is refused SCHEME.
    /// 2. Normalise the host (BE-C08): invalid is HOST_INVALID.
    /// 3. Port must be allowed (PORT).
    /// 4. An address (in any encoding) must pass the fixed address rules (IP_LITERAL when refused); a name must not be a metadata name, and a loopback name only in Development (HOST_NOT_ALLOWED).
    /// 5. The platform's own endpoints are refused whatever the host is (PLATFORM_ENDPOINT).
    /// </remarks>
    public BrowserEgressDecision Decide(string scheme, string host, int port)
    {
        var secure = string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase) || string.Equals(scheme, "wss", StringComparison.OrdinalIgnoreCase);
        var plain = string.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase) || string.Equals(scheme, "ws", StringComparison.OrdinalIgnoreCase);
        var normalised = BrowserUrlNormaliser.NormaliseHost(host);
        if (!secure && !(plain && _allowPlainHttp))
        {
            return BrowserEgressDecision.Refuse("SCHEME", normalised.Text);
        }

        if (normalised.Kind == HostKind.Invalid)
        {
            return BrowserEgressDecision.Refuse("HOST_INVALID", string.Empty);
        }

        if (!_ports.Contains(port))
        {
            return BrowserEgressDecision.Refuse("PORT", normalised.Text);
        }

        if (normalised.Kind == HostKind.Address)
        {
            if (!IPAddress.TryParse(normalised.Text.Trim('[', ']'), out var literal) || FixedDestinationProtections.CheckAddress(literal, _isDevelopment) is not null)
            {
                return BrowserEgressDecision.Refuse("IP_LITERAL", normalised.Text);
            }
        }
        else if (FixedDestinationProtections.CheckHostName(normalised.Text, _isDevelopment) is not null)
        {
            return BrowserEgressDecision.Refuse("HOST_NOT_ALLOWED", normalised.Text);
        }

        return _platformEndpoints.IsPlatformEndpoint(normalised.Text, port)
            ? BrowserEgressDecision.Refuse("PLATFORM_ENDPOINT", normalised.Text)
            : BrowserEgressDecision.Allow(normalised.Text);
    }

    /// <summary>Decides an absolute URL (the route layer and the pre-checks): the same rules as <see cref="Decide"/>.</summary>
    /// <param name="url">The URL text.</param>
    /// <returns>The decision; an unparsable or userinfo-bearing URL is refused HOST_INVALID.</returns>
    public BrowserEgressDecision DecideUrl(string? url)
    {
        if (!BrowserUrlNormaliser.TryNormaliseUrl(url, out var parsed))
        {
            return BrowserEgressDecision.Refuse("HOST_INVALID", string.Empty);
        }

        return Decide(parsed.Scheme, parsed.Host.Text, parsed.Port);
    }
}
