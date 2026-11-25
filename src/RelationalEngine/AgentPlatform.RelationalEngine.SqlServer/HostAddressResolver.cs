// File: HostAddressResolver.cs
// The DNS seam of the SqlServer adapter (threat model R30, R31). The adapter resolves the configured host name EXACTLY ONCE per call, checks EVERY returned
// address with DatabaseTargetPolicy.CheckResolved, and then connects to the first validated address by IP, so SqlClient performs no second lookup and a
// rebinding answer set cannot hide. The seam exists so tests can supply a resolver that answers a public address first and a metadata address second and
// counts its calls.

using System.Net;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>Resolves a host name to addresses.</summary>
public interface IHostAddressResolver
{
    /// <summary>Resolves a host name once.</summary>
    /// <param name="host">The configured host name (not an IP literal).</param>
    /// <param name="cancellationToken">Cancellation (the call's wall-clock deadline).</param>
    /// <returns>Every address of the answer; an empty list or an exception is DNS_FAILED.</returns>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>The system resolver.</summary>
public sealed class SystemHostAddressResolver : IHostAddressResolver
{
    /// <inheritdoc/>
    /// <remarks>One call to Dns.GetHostAddressesAsync; nothing is cached.</remarks>
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
}
