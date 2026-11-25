// File: DatabaseTargetPolicy.cs (Application layer: it uses the shared fixed protections of CredentialHosts.Domain, and a Domain project references nothing)
// The pure network and details rules for TDS targets (threat model 6.3, R30, R31, R33, R34), simplified to the FIXED PROTECTIONS (owner decision 2026-11-20; build-destination-simplification).
// There is NO operator list of servers or ports and no setting that turns a protection off: network egress is the enterprise network's job, and a login only ever goes to the destination of the
// connection a second person approved (the credential host policy and the Broker decide that; the Runner checks the actual socket destination). What stays, in code:
//   * shape of the details (server name, port, database, TLS policy, cost guard mode);
//   * the always-refused set (cloud metadata and link-local, unspecified, multicast, broadcast), shared with HTTP, mailbox and browser through FixedDestinationProtections;
//   * loopback allowed ONLY when the host environment is exactly "Development", refused in every other environment;
//   * the platform's own database endpoints (and, at connect time, the S1 fingerprint guard of the provider).
// Private and intranet addresses are allowed. Two entry points: CheckDetails (shape and name-level protections, no DNS; used at details save for fast feedback and again at connect) and
// CheckResolved (every address the engine resolved must pass; authoritative at connect, after which the adapter connects to the validated address only, so there is no second lookup and no
// rebinding window). Neither returns a value from the input: only a stable code.

using System.Net;
using System.Text.RegularExpressions;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Validation;

/// <summary>Decides whether a database target may be connected to.</summary>
public sealed class DatabaseTargetPolicy
{
    private static readonly Regex ServerPattern = new("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex InstancePattern = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\\[A-Za-z0-9_$#-]{1,64}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly PlatformEndpointSet _platformEndpoints;
    private readonly bool _isDevelopment;

    /// <summary>Creates a policy from the platform-endpoint option and the environment.</summary>
    /// <param name="options">The options (the platform's own database endpoints and the cost limit; there is no server or port list).</param>
    /// <param name="environmentName">The host environment name; Development unlocks loopback, optional TLS, trusted certificates and named instances (exact, case-sensitive).</param>
    public DatabaseTargetPolicy(RelationalEngineOptions options, string? environmentName)
    {
        ArgumentNullException.ThrowIfNull(options);
        _isDevelopment = FixedDestinationProtections.IsDevelopment(environmentName);
        QueryCostLimit = options.EffectiveQueryCostLimit();
        _platformEndpoints = new PlatformEndpointSet(options.PlatformEndpoints);
    }

    /// <summary>True when the environment is exactly Development.</summary>
    public bool IsDevelopment => _isDevelopment;

    /// <summary>The operator default of the query cost guard (S3): the integer SET QUERY_GOVERNOR_COST_LIMIT uses for a connection whose mode is Default.</summary>
    public int QueryCostLimit { get; }

    /// <summary>Checks the shape, the TLS policy and the name-level fixed protections of the details, without any DNS lookup.</summary>
    /// <param name="details">The details of a connection revision.</param>
    /// <returns>Null when acceptable, else a stable code (SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, TLS_NOT_ALLOWED).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Shape (R33): server is a plain host name, an IP literal or (Development only) host\instance; port 1-65535; database 1-128 characters with none of the control or delimiter characters.
    /// 2. TLS (R34): Optional encrypt and TrustServerCertificate are refused outside Development.
    /// 3. The platform's own endpoints are refused whatever the server says.
    /// 4. An IP literal must pass the fixed address rules (metadata and link-local always refused, loopback only in Development); a host name must not be a metadata name, and a loopback name is refused
    ///    outside Development. There is no allow-list: any other name or address is accepted here (private and intranet included).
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

        var hostForName = isInstance ? server[..server.IndexOf('\\')] : server;
        if (_platformEndpoints.IsPlatformEndpoint(hostForName, details.Port))
        {
            return RelationalErrorCodes.ServerNotAllowed;
        }

        return FixedDestinationProtections.CheckHostName(isIp ? literal!.ToString() : hostForName, _isDevelopment) is null ? null : RelationalErrorCodes.AddressNotAllowed;
    }

    /// <summary>Checks every address a host name resolved to (the authoritative check at connect, R30, R31).</summary>
    /// <param name="details">The details (already accepted by <see cref="CheckDetails"/>).</param>
    /// <param name="resolved">Every address the single resolution returned; an empty list is DNS_FAILED.</param>
    /// <returns>Null when every address passes, else a stable code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No address is DNS_FAILED.
    /// 2. Every address must pass the fixed rules (one bad answer refuses the whole host, so a rebinding answer set cannot hide). Nothing else is required: private and intranet addresses are allowed.
    /// </remarks>
    public string? CheckResolved(ConnectionDetails details, IReadOnlyList<IPAddress> resolved)
    {
        ArgumentNullException.ThrowIfNull(details);
        ArgumentNullException.ThrowIfNull(resolved);
        if (resolved.Count == 0)
        {
            return RelationalErrorCodes.DnsFailed;
        }

        return FixedDestinationProtections.CheckResolved(resolved, _isDevelopment) is null ? null : RelationalErrorCodes.AddressNotAllowed;
    }

    /// <summary>Checks one address against the fixed rules.</summary>
    /// <param name="address">The address (an IPv4 carried inside an IPv6 form is judged as IPv4).</param>
    /// <returns>Null when acceptable, else ADDRESS_NOT_ALLOWED.</returns>
    public string? CheckAddress(IPAddress address) =>
        FixedDestinationProtections.CheckAddress(address, _isDevelopment) is null ? null : RelationalErrorCodes.AddressNotAllowed;

    /// <summary>Checks a database name against the R33 rules (1-128 characters, no control characters, brackets, semicolon or quotes).</summary>
    /// <param name="database">The name.</param>
    /// <returns>True when acceptable.</returns>
    public static bool IsValidDatabaseName(string? database) =>
        !string.IsNullOrEmpty(database) && database.Length <= RelationalLimits.MaxIdentifierLength
        && !database.Any(c => char.IsControl(c) || c is '[' or ']' or ';' or '\'' or '"');
}
