// File: DefaultNetworkAddressClassifier.cs
// The production INetworkAddressClassifier: a thin public wrapper over the shared fixed protections (FixedDestinationProtections in CredentialHosts.Domain): cloud metadata, link-local,
// unspecified, multicast and broadcast addresses are always refused, and loopback only outside Development. Private (RFC 1918) and intranet addresses are allowed. Hosts register this one;
// only tests replace it. There is no configuration: the only input is whether the host environment name is exactly Development.

using System.Net;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.CredentialHosts.Domain;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>The built-in address classifier (the fixed protections).</summary>
public sealed class DefaultNetworkAddressClassifier : INetworkAddressClassifier
{
    private readonly bool _isDevelopment;

    /// <summary>Creates the classifier.</summary>
    /// <param name="isDevelopment">True when the host environment name is exactly Development (from IHostEnvironment): loopback is then allowed.</param>
    public DefaultNetworkAddressClassifier(bool isDevelopment)
    {
        _isDevelopment = isDevelopment;
    }

    /// <inheritdoc/>
    public bool IsPrivateOrReserved(IPAddress address) => FixedDestinationProtections.CheckAddress(address, _isDevelopment) is not null;
}
