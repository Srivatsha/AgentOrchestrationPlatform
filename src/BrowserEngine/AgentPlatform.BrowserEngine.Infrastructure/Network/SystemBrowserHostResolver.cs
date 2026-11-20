// File: SystemBrowserHostResolver.cs
// The production IBrowserHostResolver (BE-C06): the operating system's resolver, asked ONCE per proxied connection for ALL of a name's addresses so the proxy can refuse
// when any is private or reserved. A resolution failure is an empty answer (the proxy refuses DNS), never an exception text. Tests replace this registration with a
// resolver that answers the test host names, so no test uses public DNS.

using System.Net;
using System.Net.Sockets;
using AgentPlatform.BrowserEngine.Application.Network;

namespace AgentPlatform.BrowserEngine.Infrastructure.Network;

/// <summary>Resolves host names with the system resolver.</summary>
public sealed class SystemBrowserHostResolver : IBrowserHostResolver
{
    /// <inheritdoc/>
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            return Array.Empty<IPAddress>();
        }
    }
}
