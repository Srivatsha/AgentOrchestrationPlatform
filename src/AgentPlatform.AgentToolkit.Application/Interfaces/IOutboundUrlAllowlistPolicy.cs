// File: IOutboundUrlAllowlistPolicy.cs
// The SSRF defense port (OWASP A10, middleware-api-agent.md's OWASP checklist item explicitly
// naming this chunk's API connector). Two methods, not one, because this policy is enforced at
// two different moments for defense in depth: ValidateUrlAsync is the fast pre-flight check run
// before a request is even built (a clear TargetRejected error, no socket ever opened);
// ResolveValidatedAddressAsync is the last-mile check the actual socket connect callback re-runs
// immediately before opening a TCP connection, closing the DNS-rebinding TOCTOU gap a
// pre-flight-only check would leave open (the resolved name could point somewhere private by the
// time the connection is actually made, if only checked once, earlier).

using System.Net;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Validates an outbound target before the HTTP/API connector is allowed to call it — deny by
/// default: a target passes only if it uses an allowed scheme, its host matches the configured
/// allowlist, and every IP address it resolves to is a public, non-reserved address.
/// </summary>
public interface IOutboundUrlAllowlistPolicy
{
    /// <summary>
    /// Fast pre-flight validation of a complete target URL, run before a request is built.
    /// </summary>
    /// <param name="targetUrl">The absolute URL the connector was asked to call.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <exception cref="Domain.Exceptions.UnauthorizedTargetException">
    /// Thrown when the scheme is not http/https, the host is not on the configured allowlist, or
    /// every resolved IP address is private/loopback/link-local/otherwise reserved.
    /// </exception>
    Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct);

    /// <summary>
    /// Resolves a bare hostname to exactly one allowed IP address, for use immediately before
    /// opening a socket — the same address returned here is the address actually connected to,
    /// so a DNS answer that changes between this call and connect time can never smuggle a
    /// connection through to a different (potentially private) address.
    /// </summary>
    /// <param name="host">The hostname (no scheme/port) to resolve and validate.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <returns>One validated, allowed <see cref="IPAddress"/> to connect to.</returns>
    /// <exception cref="Domain.Exceptions.UnauthorizedTargetException">Thrown when no resolved address for <paramref name="host"/> is allowed.</exception>
    Task<IPAddress> ResolveValidatedAddressAsync(string host, CancellationToken ct);
}
