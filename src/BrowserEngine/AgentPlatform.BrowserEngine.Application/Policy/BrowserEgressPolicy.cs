// File: BrowserEgressPolicy.cs
// The pure per-request outbound decision of a browser session (BE-C05). It is applied by the per-session egress proxy to EVERY CONNECT and EVERY absolute-form
// request (so every redirect hop, frame, subresource, worker, WebSocket, popup and download is checked), and by the route layer as a second layer (no DNS here).
// Deny by default; a request is allowed only when ALL of these hold:
//   * the scheme is https or wss; http and ws only when the environment is exactly Development or Test;
//   * the port is in the engine's allowed ports (default 443);
//   * the host is a NAME (an IP literal, in any encoding, never matches: BE-C08), and it matches the connection revision's outbound host list AND the operator's
//     AgentToolkit:AllowedHosts list. An entry is an exact host or a leading-dot suffix (.example.com matches any subdomain, not the bare domain); a wildcard
//     entry (anything holding a star) never matches. An empty list refuses everything.
// Refusals carry a fixed reason code only; nothing here sees a path, a query or a header.

using System.Net;

namespace AgentPlatform.BrowserEngine.Application.Policy;

/// <summary>The outcome of one egress decision.</summary>
/// <param name="Allowed">True when the request may go out.</param>
/// <param name="Reason">A fixed reason code when refused (SCHEME, PORT, HOST_INVALID, IP_LITERAL, HOST_NOT_ALLOWED), else null.</param>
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
    private readonly HostList _connectionHosts;
    private readonly HostList _operatorHosts;
    private readonly HashSet<int> _ports;
    private readonly bool _allowPlainHttp;

    /// <summary>Creates the policy.</summary>
    /// <param name="connectionHosts">The connection revision's outbound host list.</param>
    /// <param name="operatorHosts">The operator's AgentToolkit:AllowedHosts list.</param>
    /// <param name="allowedPorts">The destination ports a page may reach.</param>
    /// <param name="allowPlainHttp">True only in Development and Test.</param>
    public BrowserEgressPolicy(IEnumerable<string> connectionHosts, IEnumerable<string> operatorHosts, IEnumerable<int> allowedPorts, bool allowPlainHttp)
    {
        _connectionHosts = new HostList(connectionHosts);
        _operatorHosts = new HostList(operatorHosts);
        _ports = new HashSet<int>(allowedPorts);
        _allowPlainHttp = allowPlainHttp;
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
    /// 2. Normalise the host (BE-C08): invalid is HOST_INVALID, an address in any encoding is IP_LITERAL.
    /// 3. Port must be allowed (PORT).
    /// 4. The host must match BOTH lists (HOST_NOT_ALLOWED).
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

        if (normalised.Kind == HostKind.Address)
        {
            return BrowserEgressDecision.Refuse("IP_LITERAL", normalised.Text);
        }

        if (!_ports.Contains(port))
        {
            return BrowserEgressDecision.Refuse("PORT", normalised.Text);
        }

        return _connectionHosts.Matches(normalised.Text) && _operatorHosts.Matches(normalised.Text)
            ? BrowserEgressDecision.Allow(normalised.Text)
            : BrowserEgressDecision.Refuse("HOST_NOT_ALLOWED", normalised.Text);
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

    /// <summary>One host list: exact names and leading-dot suffixes, all normalised; wildcard and address entries are dropped and never match.</summary>
    private sealed class HostList
    {
        private readonly HashSet<string> _exact = new(StringComparer.Ordinal);
        private readonly List<string> _suffixes = new();

        /// <summary>Builds the list from raw entries.</summary>
        /// <param name="entries">The raw entries.</param>
        public HostList(IEnumerable<string> entries)
        {
            foreach (var raw in entries)
            {
                if (string.IsNullOrWhiteSpace(raw) || raw.Contains('*'))
                {
                    continue;
                }

                var entry = raw.Trim();
                var suffix = entry.StartsWith('.');
                var host = BrowserUrlNormaliser.NormaliseHost(suffix ? entry[1..] : entry);
                if (host.Kind != HostKind.Name)
                {
                    continue;
                }

                if (suffix)
                {
                    _suffixes.Add("." + host.Text);
                }
                else
                {
                    _exact.Add(host.Text);
                }
            }
        }

        /// <summary>Tells whether a normalised name matches an entry.</summary>
        /// <param name="host">The normalised name.</param>
        /// <returns>True for an exact entry or a leading-dot suffix.</returns>
        public bool Matches(string host) => _exact.Contains(host) || _suffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal));
    }
}
