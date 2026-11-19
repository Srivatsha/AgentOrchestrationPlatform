// File: IBrowserHostResolver.cs
// The seam the egress proxy uses to turn a host NAME into addresses (BE-C06). The browser itself cannot resolve names (BE-C03), so this is the only name
// resolution a session has: the proxy asks ONCE per connection, validates EVERY answer, and connects to the validated address. Production uses the system
// resolver; tests answer the test host names (allowed.test, blocked.test, rebind.test ...) so no public DNS is ever used.

using System.Net;

namespace AgentPlatform.BrowserEngine.Application.Network;

/// <summary>Resolves a host name to its addresses.</summary>
public interface IBrowserHostResolver
{
    /// <summary>Resolves a normalised host name (never an address literal).</summary>
    /// <param name="host">The ASCII lower-case host name that already passed the egress policy.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>Every address the name resolves to; empty when it does not resolve. Never throws for a resolution failure.</returns>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}
