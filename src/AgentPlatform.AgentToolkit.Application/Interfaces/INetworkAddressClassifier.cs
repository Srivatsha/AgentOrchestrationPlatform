// File: INetworkAddressClassifier.cs
// The seam that decides whether a resolved IP address is private or reserved (loopback, RFC 1918, link-local, carrier-grade NAT, multicast...).
// The production implementation is the built-in classifier and is the ONLY one a host registers. Tests that must reach a real loopback HTTP
// server (build-connector-framework C11, C19, C20, C28, C31, C33, C35 use [HTTP] tests against a real listener) replace this one registration
// with a classifier that allows 127.0.0.1: that is the "test-only classifier hook" of the threat model. The host allow-list, the scheme and
// userinfo rules and the connect-time check stay exactly as they are.

using System.Net;

namespace AgentPlatform.AgentToolkit.Application.Interfaces;

/// <summary>Classifies a resolved address for the outbound SSRF policy.</summary>
public interface INetworkAddressClassifier
{
    /// <summary>True when the address must never be connected to.</summary>
    /// <param name="address">A resolved address.</param>
    /// <returns>True for a private, loopback, link-local or otherwise reserved address.</returns>
    bool IsPrivateOrReserved(IPAddress address);
}
