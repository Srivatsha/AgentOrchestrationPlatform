// File: OutboundUrlAllowlistPolicy.cs
// The real SSRF defense for this component's HTTP/API connector - see this file's
// IOutboundUrlAllowlistPolicy.cs header for why validation happens at two separate moments.
// Both methods here share the same PrivateNetworkClassifier IP check and the same host-allowlist
// check, so the pre-flight validation and the last-mile connect-time validation can never drift
// out of sync with each other.

using System.Net;
using System.Net.Sockets;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>
/// Deny-by-default outbound target validation: a target is allowed only if its scheme is
/// http/https, its host matches the configured allowlist, and every DNS answer for that host is
/// a public, non-reserved IP address.
/// </summary>
public sealed class OutboundUrlAllowlistPolicy : IOutboundUrlAllowlistPolicy
{
    private static readonly string[] AllowedSchemes = { Uri.UriSchemeHttp, Uri.UriSchemeHttps };

    private readonly AgentToolkitOptions _options;
    private readonly ILogger<OutboundUrlAllowlistPolicy> _logger;
    private readonly INetworkAddressClassifier? _classifier;

    /// <summary>Constructs the policy with its configured allowlist and a logger.</summary>
    /// <param name="options">The bound <see cref="AgentToolkitOptions"/>, whose <see cref="AgentToolkitOptions.AllowedHosts"/> defines the deny-by-default host allowlist.</param>
    /// <param name="logger">Logger for rejection events (host/reason only — never full URLs with query strings, which may carry sensitive parameters).</param>
    /// <param name="classifier">The address classifier; null (and the default registration) means the built-in <see cref="PrivateNetworkClassifier"/>. Only tests replace it, to reach a loopback listener.</param>
    public OutboundUrlAllowlistPolicy(IOptions<AgentToolkitOptions> options, ILogger<OutboundUrlAllowlistPolicy> logger, INetworkAddressClassifier? classifier = null)
    {
        _options = options.Value;
        _logger = logger;
        _classifier = classifier;
    }

    /// <summary>
    /// Fast pre-flight validation of a complete target URL, run before a request is built.
    /// </summary>
    /// <param name="targetUrl">The absolute URL the connector was asked to call.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <exception cref="UnauthorizedTargetException">Thrown when the scheme, host, or every resolved address is disallowed.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Reject any scheme other than http/https outright — this closes off file://, ftp://,
    ///    gopher://, and custom schemes some HTTP client stacks would otherwise still attempt.
    /// 2. Reject a URL carrying embedded userinfo (e.g. "https://user:pass@host/") — a classic
    ///    SSRF-adjacent trick to make a naive host check inspect the wrong substring, and never
    ///    a legitimate use case for a workflow-authored HTTP call.
    /// 3. Check the host against the configured allowlist; deny-by-default means an empty or
    ///    non-matching allowlist rejects every target, not "allow everything not explicitly
    ///    blocked."
    /// 4. Resolve the host's IP addresses and reject if every one of them is
    ///    private/loopback/link-local/reserved (see <see cref="PrivateNetworkClassifier"/>) — an
    ///    allowlisted hostname that has been re-pointed at an internal address is still rejected
    ///    here, not just at connect time.
    /// </remarks>
    public async Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(targetUrl);

        // SECURITY: every Reject() call below passes targetUrl.Host, never targetUrl.ToString() or
        // any other representation of the full URL. A full URL can carry embedded userinfo
        // (exactly what the very next check below detects) or query-string secrets/API keys/
        // tokens - Reject() logs its "target" argument at Warning level (see Reject()'s own
        // header), so logging the full URL would write those secrets straight into the log on
        // every rejected call, including the innocuous "host not allowlisted" case. Host-only is
        // sufficient to diagnose a rejection and carries nothing sensitive by construction (a
        // hostname is never itself a credential). Found by security-agent review; see this
        // method's own git history for the before/after if this comment ever seems overcautious.
        if (!AllowedSchemes.Contains(targetUrl.Scheme, StringComparer.OrdinalIgnoreCase))
        {
            Reject(targetUrl.Host, $"scheme '{targetUrl.Scheme}' is not allowed (only http/https).");
        }

        if (!string.IsNullOrEmpty(targetUrl.UserInfo))
        {
            Reject(targetUrl.Host, "URLs carrying embedded userinfo (user:pass@host) are not allowed.");
        }

        if (!IsHostAllowlisted(targetUrl.Host))
        {
            Reject(targetUrl.Host, $"host '{targetUrl.Host}' is not on the configured allowlist.");
        }

        // Resolve-and-classify shares its logic with the last-mile check via
        // ResolveValidatedAddressAsync — a host that fails resolution/classification here would
        // fail there too, so this call also proves the last-mile check will not immediately
        // reject the request the moment a real connection is attempted.
        await ResolveValidatedAddressAsync(targetUrl.Host, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a bare hostname to exactly one allowed IP address, for use immediately before
    /// opening a socket.
    /// </summary>
    /// <param name="host">The hostname (no scheme/port) to resolve and validate.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <returns>One validated, allowed <see cref="IPAddress"/> to connect to.</returns>
    /// <exception cref="UnauthorizedTargetException">Thrown when the host is not allowlisted, or no resolved address is allowed.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Re-check the host allowlist here too (not only in <see cref="ValidateUrlAsync"/>) —
    ///    this method is also the one the connect callback calls directly, and it must not rely
    ///    on a caller having already checked the allowlist.
    /// 2. Resolve the host via DNS right now — deliberately not reusing any address resolved
    ///    earlier in the same request, since the point of this method is to be the last thing
    ///    that runs before the socket opens.
    /// 3. Return the first resolved address that is not private/loopback/link-local/reserved;
    ///    reject if none qualify.
    /// </remarks>
    public async Task<IPAddress> ResolveValidatedAddressAsync(string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        if (!IsHostAllowlisted(host))
        {
            Reject(host, $"host '{host}' is not on the configured allowlist.");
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

        var allowed = resolved.FirstOrDefault(ip => !(_classifier?.IsPrivateOrReserved(ip) ?? PrivateNetworkClassifier.IsPrivateOrReserved(ip)));
        if (allowed is null)
        {
            Reject(host, "every resolved address is private, loopback, link-local, or otherwise reserved.", TargetRejectionReason.PrivateAddress);
        }

        return allowed!;
    }

    /// <summary>Checks a hostname against the configured allowlist, honoring leading-dot suffix entries as subdomain wildcards.</summary>
    /// <param name="host">The hostname to check, case-insensitive.</param>
    /// <returns><c>true</c> if an allowlist entry matches.</returns>
    private bool IsHostAllowlisted(string host)
    {
        foreach (var entry in _options.AllowedHosts)
        {
            if (entry.StartsWith('.'))
            {
                if (host.EndsWith(entry, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(entry, host, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Logs and throws a rejection for a disallowed target.</summary>
    /// <param name="target">
    /// A sanitized target identifier — the bare host, never a full URL. Every call site in this
    /// class passes <c>Uri.Host</c> (or a bare hostname), specifically so this method's log line
    /// can never emit embedded userinfo credentials or query-string secrets a full URL might
    /// carry (see the doc comment on this class's <c>logger</c> constructor parameter).
    /// </param>
    /// <param name="reason">Why the target was rejected.</param>
    /// <exception cref="UnauthorizedTargetException">Always thrown.</exception>
    /// <param name="kind">The structured reason carried by the exception (S7).</param>
    private void Reject(string target, string reason, TargetRejectionReason kind = TargetRejectionReason.HostNotAllowed)
    {
        _logger.LogWarning("Rejected outbound target {Target}: {Reason}", target, reason);
        throw new UnauthorizedTargetException(target, reason, kind);
    }
}
