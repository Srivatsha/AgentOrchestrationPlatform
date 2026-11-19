// File: DatabaseTargetPolicy.cs
// The pure network and details rules for TDS targets (threat model 6.3, R30, R31, R33, R34). Customer databases are private by nature, so the HTTP
// private-address block cannot be reused: this policy is DENY BY DEFAULT (an operator allow-list of host names and CIDR ranges, plus a port list)
// with an always-refused set that no list can override (cloud metadata and link-local ranges, unspecified, multicast, broadcast, the platform's own
// database endpoints) and loopback refused unless the environment is exactly "Development".
// It has two entry points: CheckDetails (shape and allow-list, no DNS; used at details save for fast feedback and again at connect) and
// CheckResolved (every address the engine resolved must pass; authoritative at connect, after which the adapter connects to the validated address
// only, so there is no second lookup and no rebinding window). Neither returns a value from the input: only a stable code.

using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace AgentPlatform.RelationalEngine.Domain;

/// <summary>Decides whether a database target may be connected to.</summary>
public sealed class DatabaseTargetPolicy
{
    private static readonly Regex ServerPattern = new("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex InstancePattern = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\\[A-Za-z0-9_$#-]{1,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly string[] LoopbackNames = { "localhost", "localhost.localdomain", "ip6-localhost", "ip6-loopback" };

    private readonly HashSet<string> _allowedNames;
    private readonly List<(IPAddress Network, int Prefix)> _allowedRanges = new();
    private readonly HashSet<int> _allowedPorts;
    private readonly List<(string Host, int? Port)> _platformEndpoints = new();
    private readonly bool _isDevelopment;

    /// <summary>Creates a policy from the operator options and the environment.</summary>
    /// <param name="options">The operator options (allow-lists, platform endpoints).</param>
    /// <param name="environmentName">The host environment name; Development unlocks loopback, optional TLS, trusted certificates and named instances (exact, case-sensitive).</param>
    public DatabaseTargetPolicy(RelationalEngineOptions options, string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(options);
        _isDevelopment = string.Equals(environmentName, RelationalConstants.DevelopmentEnvironment, StringComparison.Ordinal);
        QueryCostLimit = options.EffectiveQueryCostLimit();
        _allowedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in options.AllowedServers.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()))
        {
            if (TryParseCidr(entry, out var network, out var prefix))
            {
                _allowedRanges.Add((network, prefix));
            }
            else
            {
                _allowedNames.Add(entry);
            }
        }

        _allowedPorts = options.AllowedPorts.Count == 0 ? new HashSet<int> { 1433 } : options.AllowedPorts.ToHashSet();
        foreach (var endpoint in options.PlatformEndpoints.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()))
        {
            var colon = endpoint.LastIndexOf(':');
            if (colon > 0 && endpoint.IndexOf(':') == colon && int.TryParse(endpoint[(colon + 1)..], out var port))
            {
                _platformEndpoints.Add((endpoint[..colon], port));
            }
            else
            {
                _platformEndpoints.Add((endpoint, null));
            }
        }
    }

    /// <summary>True when the environment is exactly Development.</summary>
    public bool IsDevelopment => _isDevelopment;

    /// <summary>The operator default of the query cost guard (S3): the integer SET QUERY_GOVERNOR_COST_LIMIT uses for a connection whose mode is Default.</summary>
    public int QueryCostLimit { get; }

    /// <summary>Checks the shape, the TLS policy and the allow-list of the details, without any DNS lookup.</summary>
    /// <param name="details">The details of a connection revision.</param>
    /// <returns>Null when acceptable, else a stable code (SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, TLS_NOT_ALLOWED).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Shape (R33): server is a plain host name, an IP literal or (Development only) host\instance; port 1-65535; database 1-128 characters with none of the control or delimiter characters.
    /// 2. TLS (R34): Optional encrypt and TrustServerCertificate are refused outside Development.
    /// 3. Port must be on the allow-list (R30); the platform's own endpoints are refused whatever the list says.
    /// 4. The host must be on the allow-list by name, or be an IP literal inside an allowed range, and an IP literal must pass the always-refused ranges.
    /// 5. Loopback names and literals are refused outside Development.
    /// </remarks>
    public string? CheckDetails(ConnectionDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        var server = details.Server ?? string.Empty;
        var isIp = IPAddress.TryParse(server, out var literal);
        var isInstance = _isDevelopment && InstancePattern.IsMatch(server);
        if (!isIp && !isInstance && !ServerPattern.IsMatch(server))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        if (details.Port is < 1 or > 65535 || !IsValidDatabaseName(details.Database))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        // S3: the cost guard shape (Custom needs a limit of 1 to 10,000; any other mode carries none).
        if (!Enum.IsDefined(details.CostGuardMode)
            || (details.CostGuardMode == CostGuardMode.Custom ? details.CostGuardLimit is not (>= 1 and <= RelationalLimits.MaxQueryCostLimit) : details.CostGuardLimit is not null))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        if (!Enum.IsDefined(details.Encrypt) || (!_isDevelopment && (details.Encrypt == EncryptMode.Optional || details.TrustServerCertificate)))
        {
            return RelationalErrorCodes.TlsNotAllowed;
        }

        if (!_allowedPorts.Contains(details.Port))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        var hostForName = isInstance ? server[..server.IndexOf('\\')] : server;
        if (IsPlatformEndpoint(hostForName, details.Port))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        if (isIp)
        {
            var addressProblem = CheckAddress(literal!);
            if (addressProblem is not null)
            {
                return addressProblem;
            }

            return IsInAllowedRange(literal!) || _allowedNames.Contains(server) ? null : RelationalErrorCodes.ServerNotAllowed;
        }

        if (IsLoopbackName(hostForName) && !_isDevelopment)
        {
            return RelationalErrorCodes.AddressNotAllowed;
        }

        return _allowedNames.Contains(hostForName) ? null : RelationalErrorCodes.ServerNotAllowed;
    }

    /// <summary>Checks every address a host name resolved to (the authoritative check at connect, R30, R31).</summary>
    /// <param name="details">The details (already accepted by <see cref="CheckDetails"/>).</param>
    /// <param name="resolved">Every address the single resolution returned; an empty list is DNS_FAILED.</param>
    /// <returns>Null when every address passes, else a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No address is DNS_FAILED.
    /// 2. Every address must pass the always-refused rules and loopback rule (one bad answer refuses the whole host, so a rebinding answer set cannot hide).
    /// 3. A host allowed by NAME needs nothing more; a host allowed only by RANGE needs every address inside an allowed range.
    /// </remarks>
    public string? CheckResolved(ConnectionDetails details, IReadOnlyList<IPAddress> resolved)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(resolved);
        if (resolved.Count == 0)
        {
            return RelationalErrorCodes.DnsFailed;
        }

        foreach (var address in resolved)
        {
            var problem = CheckAddress(address);
            if (problem is not null)
            {
                return problem;
            }
        }

        var server = details.Server;
        var hostForName = server.Contains('\\') ? server[..server.IndexOf('\\')] : server;
        if (_allowedNames.Contains(hostForName) || _allowedNames.Contains(server))
        {
            return null;
        }

        return resolved.All(IsInAllowedRange) ? null : RelationalErrorCodes.ServerNotAllowed;
    }

    /// <summary>Checks one address against the always-refused ranges and the loopback rule.</summary>
    /// <param name="address">The address (an IPv4-mapped IPv6 address is unwrapped first).</param>
    /// <returns>Null when acceptable, else ADDRESS_NOT_ALLOWED.</returns>
    public string? CheckAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return _isDevelopment ? null : RelationalErrorCodes.AddressNotAllowed;
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (bytes[0] == 0 || (bytes[0] == 169 && bytes[1] == 254) || bytes[0] >= 224
                || (bytes[0] == 100 && bytes[1] == 100 && bytes[2] == 100 && bytes[3] == 200))
            {
                return RelationalErrorCodes.AddressNotAllowed;
            }

            return null;
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var isUnspecified = bytes.All(b => b == 0);
            var isLinkLocal = bytes[0] == 0xfe && (bytes[1] & 0xc0) == 0x80;
            var isMulticast = bytes[0] == 0xff;
            var isEc2Metadata = address.Equals(IPAddress.Parse("fd00:ec2::254"));
            return isUnspecified || isLinkLocal || isMulticast || isEc2Metadata ? RelationalErrorCodes.AddressNotAllowed : null;
        }

        return RelationalErrorCodes.AddressNotAllowed;
    }

    /// <summary>Checks a database name against the R33 rules (1-128 characters, no control characters, brackets, semicolon or quotes).</summary>
    /// <param name="database">The name.</param>
    /// <returns>True when acceptable.</returns>
    public static bool IsValidDatabaseName(string? database) =>
        !string.IsNullOrEmpty(database) && database.Length <= RelationalLimits.MaxIdentifierLength
        && !database.Any(c => char.IsControl(c) || c is '[' or ']' or ';' or '\'' or '"');

    /// <summary>Gets whether a host name is one of the loopback names.</summary>
    /// <param name="host">The host.</param>
    /// <returns>True for localhost and the usual aliases.</returns>
    private static bool IsLoopbackName(string host) => LoopbackNames.Contains(host, StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets whether the host and port are one of the platform's own database endpoints.</summary>
    /// <param name="host">The host.</param>
    /// <param name="port">The port.</param>
    /// <returns>True when listed.</returns>
    private bool IsPlatformEndpoint(string host, int port) =>
        _platformEndpoints.Any(e => string.Equals(e.Host, host, StringComparison.OrdinalIgnoreCase) && (e.Port is null || e.Port == port));

    /// <summary>Gets whether an address lies in an allowed CIDR range.</summary>
    /// <param name="address">The address.</param>
    /// <returns>True when inside a listed range of the same family.</returns>
    private bool IsInAllowedRange(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return _allowedRanges.Any(r => r.Network.AddressFamily == address.AddressFamily && Matches(r.Network, r.Prefix, address));
    }

    /// <summary>Tests an address against a network and prefix length.</summary>
    /// <param name="network">The network address.</param>
    /// <param name="prefix">The prefix length in bits.</param>
    /// <param name="address">The address.</param>
    /// <returns>True when the first prefix bits are equal.</returns>
    private static bool Matches(IPAddress network, int prefix, IPAddress address)
    {
        var a = network.GetAddressBytes();
        var b = address.GetAddressBytes();
        var whole = prefix / 8;
        for (var i = 0; i < whole; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }

        var rest = prefix % 8;
        if (rest == 0)
        {
            return true;
        }

        var mask = (byte)(0xff << (8 - rest));
        return (a[whole] & mask) == (b[whole] & mask);
    }

    /// <summary>Parses "address/prefix".</summary>
    /// <param name="text">The entry.</param>
    /// <param name="network">The network address.</param>
    /// <param name="prefix">The prefix length.</param>
    /// <returns>True when the entry is a CIDR range.</returns>
    private static bool TryParseCidr(string text, out IPAddress network, out int prefix)
    {
        network = IPAddress.None;
        prefix = 0;
        var slash = text.IndexOf('/');
        if (slash <= 0 || !IPAddress.TryParse(text[..slash], out var parsed) || !int.TryParse(text[(slash + 1)..], out prefix))
        {
            return false;
        }

        var max = parsed.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > max)
        {
            return false;
        }

        network = parsed;
        return true;
    }
}
