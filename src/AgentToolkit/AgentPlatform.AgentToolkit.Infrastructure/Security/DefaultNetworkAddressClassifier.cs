// File: DefaultNetworkAddressClassifier.cs
// The production INetworkAddressClassifier: a thin public wrapper over the internal PrivateNetworkClassifier (loopback, RFC 1918, link-local,
// carrier-grade NAT, multicast and reserved ranges are never connected to). Hosts register this one; only tests replace it (see the interface).

using System.Net;
using AgentPlatform.AgentToolkit.Application.Interfaces;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>The built-in address classifier.</summary>
public sealed class DefaultNetworkAddressClassifier : INetworkAddressClassifier
{
    /// <inheritdoc/>
    public bool IsPrivateOrReserved(IPAddress address) => PrivateNetworkClassifier.IsPrivateOrReserved(address);
}
