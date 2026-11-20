// File: IOutboundUrlAllowlistPolicy.cs
// The SSRF defense port (OWASP A10). Two methods, not one, because this policy is enforced at two different moments for defense in depth: ValidateUrlAsync is the fast pre-flight check run
// before a request is even built (a clear TargetRejected error, no socket ever opened); ResolveValidatedAddressAsync is the last-mile check the actual socket connect callback re-runs
// immediately before opening a TCP connection, closing the DNS-rebinding TOCTOU gap a pre-flight-only check would leave open.
// Owner decision 2026-11-20: the policy is the FIXED PROTECTIONS only (no host allow-list, no setting): see FixedDestinationProtections in CredentialHosts.Domain.

using System.Net;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>
/// Validates an outbound target before the HTTP/API connector is allowed to call it: a target passes only if it uses an allowed scheme, it is not one of the platform's own endpoints, and
/// every IP address it resolves to passes the fixed protections (no cloud metadata or link-local address; loopback only in Development; private and intranet addresses allowed).
/// </summary>
public interface IOutboundUrlAllowlistPolicy
{
    /// <summary>
    /// Fast pre-flight validation of a complete target URL, run before a request is built.
    /// </summary>
    /// <param name="targetUrl">The absolute URL the connector was asked to call.</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <exception cref="Domain.Exceptions.UnauthorizedTargetException">
    /// Thrown when the scheme is not http/https, the target is a platform endpoint, or a resolved IP address is a metadata, link-local or (outside Development) loopback address.
    /// </exception>
    Task ValidateUrlAsync(Uri targetUrl, CancellationToken ct);

    /// <summary>
    /// Resolves a bare hostname to exactly one allowed IP address, for use immediately before opening a socket: the same address returned here is the address actually connected to,
    /// so a DNS answer that changes between this call and connect time can never smuggle a connection through to a refused address.
    /// </summary>
    /// <param name="host">The hostname (no scheme/port) to resolve and validate.</param>
    /// <param name="port">The destination port (the platform's own endpoints are judged by host and port).</param>
    /// <param name="ct">Cancellation for the DNS resolution this performs.</param>
    /// <returns>One validated, allowed <see cref="IPAddress"/> to connect to.</returns>
    /// <exception cref="Domain.Exceptions.UnauthorizedTargetException">Thrown when the target is a platform endpoint or no resolved address for <paramref name="host"/> is allowed.</exception>
    Task<IPAddress> ResolveValidatedAddressAsync(string host, int port, CancellationToken ct);
}
