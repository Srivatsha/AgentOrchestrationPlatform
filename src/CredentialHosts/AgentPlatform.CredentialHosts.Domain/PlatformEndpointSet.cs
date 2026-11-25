// File: PlatformEndpointSet.cs
// The platform's OWN endpoints, which no outbound path may ever connect to (owner decision 2026-11-20; fixed protection of build-destination-simplification, the successor of the S1 guard
// and the per-engine platform endpoint lists). The set is DERIVED by the host from the platform's own configuration (the ConnectionStrings of the platform databases, the Platform API
// and Credential Broker addresses, the host's own listening URLs); it is not a list a user edits and no setting can remove an entry. Pure: no I/O, no configuration type.
// Matching is on the normalised host name (or literal) and the port; an endpoint given without a port (a database host with a named instance) matches every port; a loopback endpoint
// matches every loopback spelling (localhost, 127.0.0.1, ::1) on the same port, so "localhost:5000" cannot be dodged with "127.0.0.1:5000".
// SE-D05 (revision cycle 1): names alone can be dodged with an IP literal or another alias of the same server, so the set ALSO matches by resolved ADDRESS and port. It holds a snapshot of
// the addresses its endpoints resolve to (IP-literal endpoints from the start; names and, for a wildcard listen URL, the host's own interface addresses on that port, supplied by the host's
// refresher at start-up and periodically: CredentialHosts.Infrastructure PlatformEndpointAddressRefresher). Every engine compares the RESOLVED destination address and port with
// IsPlatformAddress at connect time. The snapshot is replaced atomically; this class still does no I/O.

using System.Net;

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>The set of host and port pairs that belong to the platform itself.</summary>
public sealed class PlatformEndpointSet
{
    private readonly List<(string Host, int? Port)> _endpoints = new();
    private readonly List<(IPAddress Address, int? Port)> _literalAddresses = new();
    private readonly List<int> _wildcardPorts = new();
    private volatile IReadOnlyList<(IPAddress Address, int? Port)> _addresses;

    /// <summary>Creates a set from endpoint texts (<c>host</c>, <c>host:port</c> or <c>[ipv6]:port</c>).</summary>
    /// <param name="endpoints">The endpoint texts; blank entries are ignored.</param>
    public PlatformEndpointSet(IEnumerable<string> endpoints)
        : this(endpoints, Array.Empty<int>())
    {
    }

    /// <summary>Creates a set from endpoint texts and the ports of wildcard listen URLs (whose addresses are the host's own interface addresses).</summary>
    /// <param name="endpoints">The endpoint texts; blank entries are ignored.</param>
    /// <param name="wildcardListenPorts">Ports the host listens on for every local address (<c>*</c>, <c>+</c>, <c>0.0.0.0</c>, <c>[::]</c>).</param>
    /// <remarks>Steps: parse each endpoint; an IP-literal endpoint contributes its address to the address snapshot at once; remember the wildcard ports for the refresher.</remarks>
    public PlatformEndpointSet(IEnumerable<string> endpoints, IEnumerable<int> wildcardListenPorts)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(wildcardListenPorts);
        foreach (var raw in endpoints.Where(e => !string.IsNullOrWhiteSpace(e)).Select(e => e.Trim()))
        {
            var parsed = Parse(raw);
            _endpoints.Add(parsed);
            if (IPAddress.TryParse(parsed.Host, out var literal))
            {
                _literalAddresses.Add((Canonical(literal), parsed.Port));
            }
        }

        _wildcardPorts.AddRange(wildcardListenPorts.Where(p => p is >= 1 and <= 65535).Distinct());
        _addresses = _literalAddresses.ToArray();
    }

    /// <summary>The endpoint names (not IP literals, not loopback spellings, not SQL Server's local shorthand ".") a refresher resolves, with their ports (null: every port).</summary>
    public IReadOnlyList<(string Host, int? Port)> NamesToResolve =>
        _endpoints.Where(e => !IPAddress.TryParse(e.Host, out _) && !IsLoopbackSpelling(e.Host) && e.Host != ".").ToArray();

    /// <summary>The ports of wildcard listen URLs: the host's own interface addresses on these ports are platform endpoints.</summary>
    public IReadOnlyList<int> WildcardListenPorts => _wildcardPorts;

    /// <summary>The current address snapshot (IP-literal endpoints plus the last resolution).</summary>
    public IReadOnlyList<(IPAddress Address, int? Port)> ResolvedAddresses => _addresses;

    /// <summary>Replaces the resolved part of the address snapshot (the IP-literal endpoints always stay).</summary>
    /// <param name="resolved">The addresses the endpoint names resolved to and the host's interface addresses for the wildcard ports, each with its port (null: every port).</param>
    /// <remarks>Steps: canonicalise (IPv4-mapped IPv6 as IPv4), union with the literal endpoints, publish atomically.</remarks>
    public void UpdateResolvedAddresses(IEnumerable<(IPAddress Address, int? Port)> resolved)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        _addresses = _literalAddresses.Concat(resolved.Select(r => (Canonical(r.Address), r.Port))).Distinct().ToArray();
    }

    /// <summary>True when a RESOLVED destination address and port belong to the platform itself (SE-D05): any alias or IP literal of a platform endpoint is caught.</summary>
    /// <param name="address">The address about to be connected to.</param>
    /// <param name="port">The destination port.</param>
    /// <returns>True when matched.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Build the candidates: the canonical address itself plus every IPv4 address an IPv6 form may carry (FixedDestinationProtections.UnwrapAll: NAT64, local-use NAT64 layouts,
    ///    IPv4-compatible, 6to4), so <c>[64:ff9b::a00:5]:5000</c> matches a platform endpoint at 10.0.0.5:5000 (SE-D11).
    /// 2. Any candidate matching a snapshot entry with the same address and the same port (or an entry with no port) matches.
    /// 3. A loopback address (judged on the unwrapped forms too) also matches any loopback-spelled endpoint on that port (as the name rule does).
    /// </remarks>
    public bool IsPlatformAddress(IPAddress address, int port)
    {
        ArgumentNullException.ThrowIfNull(address);
        var candidate = Canonical(address);
        var candidates = FixedDestinationProtections.UnwrapAll(candidate).Select(Canonical).Prepend(candidate).Distinct().ToArray();
        foreach (var (known, knownPort) in _addresses)
        {
            if ((knownPort is null || knownPort == port) && candidates.Any(known.Equals))
            {
                return true;
            }
        }

        if (FixedDestinationProtections.IsLoopbackAddress(candidate))
        {
            foreach (var (endpointHost, endpointPort) in _endpoints)
            {
                if ((endpointPort is null || endpointPort == port) && IsLoopbackSpelling(endpointHost))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>An empty set.</summary>
    public static PlatformEndpointSet Empty { get; } = new(Array.Empty<string>());

    /// <summary>The number of endpoints in the set.</summary>
    public int Count => _endpoints.Count;

    /// <summary>True when the host and port are one of the platform's own endpoints.</summary>
    /// <param name="host">The host name or literal (brackets and a trailing dot are ignored).</param>
    /// <param name="port">The port.</param>
    /// <returns>True when matched.</returns>
    /// <remarks>Steps: normalise the host text; for each endpoint, the port must match (or the endpoint has none), and the hosts are equal ordinally, or both are loopback spellings.</remarks>
    public bool IsPlatformEndpoint(string? host, int port)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var candidate = Clean(host);
        var candidateLoopback = IsLoopbackSpelling(candidate);
        foreach (var (endpointHost, endpointPort) in _endpoints)
        {
            if (endpointPort is not null && endpointPort != port)
            {
                continue;
            }

            if (string.Equals(endpointHost, candidate, StringComparison.OrdinalIgnoreCase) || (candidateLoopback && IsLoopbackSpelling(endpointHost)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads "Server=", "Data Source=" and "Address=" from SQL Server connection strings (no driver needed).</summary>
    /// <param name="connectionStrings">The connection strings.</param>
    /// <returns>Endpoint texts as <c>host</c> or <c>host:port</c>; a named instance contributes its host part with no port.</returns>
    /// <remarks>Steps: split each string on ';', find the server key, drop a protocol prefix (tcp:), split "host,port", keep the host before any backslash (an instance has no fixed port: no port is recorded).</remarks>
    public static IEnumerable<string> FromConnectionStrings(IEnumerable<string?> connectionStrings)
    {
        foreach (var text in connectionStrings)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = part.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                var key = part[..equals].Trim();
                if (!key.Equals("Server", StringComparison.OrdinalIgnoreCase) && !key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) && !key.Equals("Address", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = part[(equals + 1)..].Trim();
                if (value.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
                {
                    value = value[4..];
                }

                var comma = value.IndexOf(',');
                var host = comma >= 0 ? value[..comma] : value;
                var backslash = host.IndexOf('\\');
                var hasInstance = backslash >= 0;
                if (hasInstance)
                {
                    host = host[..backslash];
                }

                if (host.Length == 0)
                {
                    continue;
                }

                yield return comma >= 0 && !hasInstance && int.TryParse(value[(comma + 1)..], out var port) ? $"{host}:{port}" : host;
            }
        }
    }

    /// <summary>Builds the set from a host's flattened configuration (<c>IConfiguration.AsEnumerable()</c>): the platform's own endpoints, derived and never edited by a user.</summary>
    /// <param name="settings">Every configuration key and value of the host.</param>
    /// <returns>The set.</returns>
    /// <remarks>
    /// Steps: every <c>ConnectionStrings:*</c> value contributes its database server (host, and port when it names one); the keys <c>PlatformApi:BaseAddress</c>, <c>CredentialBrokerBaseAddress</c>,
    /// <c>urls</c> and <c>ASPNETCORE_URLS</c> and every <c>Kestrel:Endpoints:*:Url</c> contribute their host and port (a wildcard listen host counts as loopback). Nothing is read from the environment
    /// directly and no key can switch an entry off.
    /// </remarks>
    public static PlatformEndpointSet FromSettings(IEnumerable<KeyValuePair<string, string?>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var all = settings.Where(s => !string.IsNullOrWhiteSpace(s.Value)).ToList();
        var endpoints = new List<string>();
        endpoints.AddRange(FromConnectionStrings(all.Where(s => s.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)).Select(s => s.Value)));
        endpoints.AddRange(FromUrls(all.Where(s =>
            s.Key.Equals("PlatformApi:BaseAddress", StringComparison.OrdinalIgnoreCase)
            || s.Key.Equals("CredentialBrokerBaseAddress", StringComparison.OrdinalIgnoreCase)
            || s.Key.Equals("urls", StringComparison.OrdinalIgnoreCase)
            || s.Key.Equals("ASPNETCORE_URLS", StringComparison.OrdinalIgnoreCase)
            || (s.Key.StartsWith("Kestrel:Endpoints:", StringComparison.OrdinalIgnoreCase) && s.Key.EndsWith(":Url", StringComparison.OrdinalIgnoreCase))).Select(s => s.Value)));
        var listenUrls = all.Where(s =>
            s.Key.Equals("urls", StringComparison.OrdinalIgnoreCase)
            || s.Key.Equals("ASPNETCORE_URLS", StringComparison.OrdinalIgnoreCase)
            || (s.Key.StartsWith("Kestrel:Endpoints:", StringComparison.OrdinalIgnoreCase) && s.Key.EndsWith(":Url", StringComparison.OrdinalIgnoreCase))).Select(s => s.Value);
        return new PlatformEndpointSet(endpoints, WildcardPorts(listenUrls));
    }

    /// <summary>Reads the ports of wildcard listen URLs (<c>*</c>, <c>+</c>, <c>0.0.0.0</c> or <c>[::]</c> as the host).</summary>
    /// <param name="urls">Listen URL texts (semicolon-separated values are split).</param>
    /// <returns>The ports (the scheme default when none is named).</returns>
    /// <remarks>Steps: split each value; keep the pieces whose host is a wildcard; read the port after replacing the wildcard with a name the URI parser accepts.</remarks>
    public static IEnumerable<int> WildcardPorts(IEnumerable<string?> urls)
    {
        foreach (var text in urls)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var piece in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var isWildcard = piece.Contains("://*", StringComparison.Ordinal) || piece.Contains("://+", StringComparison.Ordinal)
                    || piece.Contains("://0.0.0.0", StringComparison.Ordinal) || piece.Contains("://[::]", StringComparison.Ordinal);
                if (!isWildcard)
                {
                    continue;
                }

                var normalised = piece.Replace("://*", "://localhost", StringComparison.Ordinal).Replace("://+", "://localhost", StringComparison.Ordinal)
                    .Replace("://0.0.0.0", "://localhost", StringComparison.Ordinal).Replace("://[::]", "://localhost", StringComparison.Ordinal);
                if (Uri.TryCreate(normalised, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    yield return uri.Port;
                }
            }
        }
    }

    /// <summary>Reads host and port from absolute URLs or listen URLs (a '*', '+' or '0.0.0.0' host in a listen URL means every local name and is recorded as loopback).</summary>
    /// <param name="urls">The URL texts (a semicolon-separated ASPNETCORE_URLS value is split).</param>
    /// <returns>Endpoint texts <c>host:port</c> (the scheme default port when the URL names none).</returns>
    public static IEnumerable<string> FromUrls(IEnumerable<string?> urls)
    {
        foreach (var text in urls)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var piece in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var normalised = piece.Replace("://*", "://localhost", StringComparison.Ordinal).Replace("://+", "://localhost", StringComparison.Ordinal).Replace("://0.0.0.0", "://localhost", StringComparison.Ordinal);
                if (Uri.TryCreate(normalised, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    yield return uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host.Trim('[', ']')}]:{uri.Port}" : $"{uri.Host}:{uri.Port}";
                }
            }
        }
    }

    /// <summary>Parses one endpoint text.</summary>
    private static (string Host, int? Port) Parse(string text)
    {
        if (text.StartsWith('['))
        {
            var close = text.IndexOf(']');
            if (close > 0)
            {
                var host = text[1..close];
                return int.TryParse(text[(close + 1)..].TrimStart(':'), out var p) ? (host, p) : (host, null);
            }
        }

        var colon = text.LastIndexOf(':');
        if (colon > 0 && text.IndexOf(':') == colon && int.TryParse(text[(colon + 1)..], out var port))
        {
            return (Clean(text[..colon]), port);
        }

        return (Clean(text), null);
    }

    /// <summary>The canonical form of an address: IPv4-mapped IPv6 as IPv4, scope id dropped.</summary>
    private static IPAddress Canonical(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return address.MapToIPv4();
        }

        return address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? new IPAddress(address.GetAddressBytes()) : address;
    }

    /// <summary>Removes brackets and one trailing dot.</summary>
    private static string Clean(string host) => host.Trim().Trim('[', ']').TrimEnd('.');

    /// <summary>True for a loopback name or literal.</summary>
    private static bool IsLoopbackSpelling(string host) =>
        FixedDestinationProtections.IsLoopbackName(host) || (IPAddress.TryParse(host, out var address) && FixedDestinationProtections.IsLoopbackAddress(address));
}
