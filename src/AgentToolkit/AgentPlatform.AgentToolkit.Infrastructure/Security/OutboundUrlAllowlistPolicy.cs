// File: OutboundUrlAllowlistPolicy.cs
// The SSRF defense for this component's HTTP/API connector, simplified to the FIXED PROTECTIONS (owner decision 2026-11-20; build-destination-simplification). There is no host allow-list and
// no setting: network egress is the enterprise network's job, and a credential only ever goes to the destination of an approved connection (the credential host policy and the socket-level
// CredentialBoundHost assertion decide that). What stays, in code: http and https only, no userinfo, never the platform's own endpoints, never a cloud metadata or link-local address, and
// loopback only when the host environment is exactly Development. Both methods share the same rules, so the pre-flight validation and the last-mile connect-time validation can never drift.
// Private and intranet addresses are allowed.

using System.Net;
using System.Net.Sockets;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>
/// Outbound target validation by the fixed protections: a target is allowed only if its scheme is http/https, it is not one of the platform's own endpoints, and every DNS answer for its host
/// passes <see cref="FixedDestinationProtections"/> (no metadata or link-local address; loopback only in Development).
/// </summary>
public sealed class OutboundUrlAllowlistPolicy : IOutboundUrlAllowlistPolicy
{
    private static readonly string[] AllowedSchemes = { Uri.UriSchemeHttp, Uri.UriSchemeHttps };

    private readonly ILogger<OutboundUrlAllowlistPolicy> _logger;
    private readonly INetworkAddressClassifier _classifier;
    private readonly PlatformEndpointSet _platformEndpoints;
    private readonly bool _isDevelopment;

    /// <summary>Constructs the policy.</summary>
    /// <param name="logger">Logger for rejection events (host/reason only: never full URLs with query strings, which may carry sensitive parameters).</param>
    /// <param name="classifier">The address classifier (the fixed-protection classifier in production; only tests replace it, to reach a loopback listener without Development).</param>
    /// <param name="platformEndpoints">The platform's own endpoints, which are never a valid target.</param>
    /// <param name="isDevelopment">True when the host environment name is exactly Development (from IHostEnvironment, never a setting): loopback host names are then allowed.</param>
    public OutboundUrlAllowlistPolicy(ILogger<OutboundUrlAllowlistPolicy> logger, INetworkAddressClassifier classifier, PlatformEndpointSet platformEndpoints, bool isDevelopment)
    {
        _logger = logger;
        _classifier = classifier;
        _platformEndpoints = platformEndpoints;
        _isDevelopment = isDevelopment;
    }

    /// <summary>
    /// Fast pre-flight validation of a complete target URL, run before a request is built.
    /// </summary>
    /// <param name="targetUrl">The absolute URL the connector was asked to call.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <exception cref="UnauthorizedTargetException">Thrown when the scheme, the host or any resolved address is refused.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject any scheme other than http/https outright (file://, ftp://, gopher:// and custom schemes).
    /// 2. Reject a URL carrying embedded userinfo (a classic trick to make a naive host check inspect the wrong substring).
    /// 3. Reject the platform's own endpoints (host and port) and a metadata host name; loopback names only in Development.
    /// 4. Resolve the host and require every answer to pass the fixed protections (see <see cref="ResolveValidatedAddressAsync"/>).
    /// </remarks>
    public async Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targetUrl);

        // SECURITY: every Reject() call below passes targetUrl.Host, never targetUrl.ToString() or any other representation of the full URL: a full URL can carry embedded
        // userinfo or query-string secrets/API keys/tokens, and Reject() logs its "target" argument at Warning level.
        if (!AllowedSchemes.Contains(targetUrl.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            Reject(targetUrl.Host, $"scheme '{targetUrl.Scheme}' is not allowed (only http/https).");
        }

        if (!string.IsNullOrEmpty(targetUrl.UserInfo))
        {
            Reject(targetUrl.Host, "URLs carrying embedded userinfo (user:pass@host) are not allowed.");
        }

        await ResolveValidatedAddressAsync(targetUrl.Host, targetUrl.Port, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a bare hostname to exactly one allowed IP address, for use immediately before opening a socket.
    /// </summary>
    /// <param name="host">The hostname (no scheme/port) to resolve and validate.</param>
    /// <param name="port">The destination port (the platform's own endpoints are judged by host and port).</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <returns>One validated, allowed <see cref="IPAddress"/> to connect to.</returns>
    /// <exception cref="UnauthorizedTargetException">Thrown when the target is a platform endpoint, or no resolved address is allowed.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Re-check the platform endpoints and the host name here too (this is the method the connect callback calls directly and it must not rely on a caller having checked).
    /// 2. Resolve the host via DNS right now (an IP literal is its own answer): deliberately not reusing any earlier answer, since this is the last thing that runs before the socket opens.
    /// 3. EVERY answer must pass the classifier (one refused answer refuses the host, so a rebinding answer set cannot hide a refused address among good ones).
    /// 4. No answer may be one of the platform's own endpoints by address and port (SE-D05: an IP literal or alias of a platform server); return the first.
    /// </remarks>
    public async Task<IPAddress> ResolveValidatedAddressAsync(string host, int port, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (_platformEndpoints.IsPlatformEndpoint(host, port))
        {
            Reject(host, "the target is one of this platform's own endpoints.", TargetRejectionReason.PrivateAddress);
        }

        if (FixedDestinationProtections.CheckHostName(host, _isDevelopment) is not null)
        {
            Reject(host, "the host is a metadata, link-local or loopback name that is not allowed here.", TargetRejectionReason.PrivateAddress);
        }

        IPAddress[] resolved;
        try
        {
            resolved = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            throw new UnauthorizedTargetException(host, $"DNS resolution failed: {ex.Message}", TargetRejectionReason.DnsFailed);
        }

        if (resolved.Length == 0 || resolved.Any(_classifier.IsPrivateOrReserved))
        {
            Reject(host, "a resolved address is a metadata, link-local or loopback address that is not allowed here.", TargetRejectionReason.PrivateAddress);
        }

        // SE-D05: the platform's own endpoints by RESOLVED address and port too, so an IP literal or another alias of a platform server is refused like its name.
        if (resolved.Any(address => _platformEndpoints.IsPlatformAddress(address, port)))
        {
            Reject(host, "a resolved address is one of this platform's own endpoints.", TargetRejectionReason.PrivateAddress);
        }

        return resolved[0];
    }

    /// <summary>Logs and throws a rejection for a disallowed target.</summary>
    /// <param name="target">A sanitized target identifier: the bare host, never a full URL (so the log line can never emit embedded userinfo credentials or query-string secrets).</param>
    /// <param name="reason">Why the target was rejected.</param>
    /// <param name="kind">The structured reason carried by the exception (S7).</param>
    /// <exception cref="UnauthorizedTargetException">Always thrown.</exception>
    private void Reject(string target, string reason, TargetRejectionReason kind = TargetRejectionReason.HostNotAllowed)
    {
        _logger.LogWarning("Rejected outbound target {Target}: {Reason}", target, reason);
        throw new UnauthorizedTargetException(target, reason, kind);
    }
}
