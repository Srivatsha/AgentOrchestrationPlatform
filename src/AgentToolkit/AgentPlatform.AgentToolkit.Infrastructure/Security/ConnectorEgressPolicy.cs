// File: ConnectorEgressPolicy.cs
// Builds the base-URL policy (build-connector-framework C21) for a host that RUNS connections: the Runner re-applies it to every definition call and
// every connection test, so a policy that tightened after a revision was activated takes effect at once. It reads the same configuration the
// Platform API's authoring side reads (Connectors:AllowInsecureHttp, Connectors:AllowedPorts and the host allow-list AgentToolkit:AllowedHosts) but
// takes the environment name from the host, not from a process variable, so "never http in Production" holds whatever the process environment says.

using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Configuration;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>Builds the C21 base-URL policy for the running side.</summary>
public static class ConnectorEgressPolicy
{
    /// <summary>Builds the policy.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns>The policy.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read Connectors:AllowInsecureHttp; force it false in every environment except Development and Test (CC-F11: a staging or custom-named environment
    ///    must not send a credential over http). Plain http to a loopback host is not special-cased: loopback targets stay refused by the egress policy.
    /// 2. Read Connectors:AllowedPorts, defaulting to 443 (and 80 when http is allowed).
    /// 3. Match hosts like the outbound policy: exact name, or a leading-dot entry as a subdomain suffix, case-insensitive.
    /// </remarks>
    public static BaseUrlPolicy Build(IConfiguration configuration, string environmentName)
    {
        var allowHttp = configuration.GetValue<bool>("Connectors:AllowInsecureHttp")
            && BaseUrlPolicy.IsHttpTolerated(environmentName);
        var ports = configuration.GetSection("Connectors:AllowedPorts").Get<int[]>() is { Length: > 0 } configured
            ? configured.ToHashSet()
            : (allowHttp ? new HashSet<int> { 443, 80 } : new HashSet<int> { 443 });
        var hosts = configuration.GetSection("AgentToolkit:AllowedHosts").Get<string[]>() ?? Array.Empty<string>();
        return new BaseUrlPolicy(
            allowHttp,
            ports,
            host => hosts.Any(entry => entry.StartsWith('.')
                ? host.EndsWith(entry, StringComparison.OrdinalIgnoreCase)
                : string.Equals(entry, host, StringComparison.OrdinalIgnoreCase)));
    }
}
