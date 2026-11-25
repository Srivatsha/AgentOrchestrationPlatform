// File: ConnectorEgressPolicy.cs
// Builds the base-URL policy (build-connector-framework C21) for a host that RUNS connections: the Runner re-applies it to every definition call and every connection test, so a rule that
// tightened after a revision was activated takes effect at once. Owner decision 2026-11-20: there is no host allow-list and no port list; what remains is Connectors:AllowInsecureHttp
// (not a host list; honoured only in Development and Test), the environment name taken from the host (never a setting or a process variable) and the platform's own endpoints derived from
// the host's own configuration. A host that still carries the retired keys (AgentToolkit:AllowedHosts, Connectors:AllowedPorts) logs ONCE that they are no longer used.

using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentToolkit.Infrastructure.Security;

/// <summary>Builds the C21 base-URL policy for the running side.</summary>
public static class ConnectorEgressPolicy
{
    /// <summary>The configuration keys retired by build-destination-simplification (key names only are ever logged).</summary>
    public static readonly string[] RetiredKeys = { "AgentToolkit:AllowedHosts", "Connectors:AllowedPorts" };

    /// <summary>Builds the policy.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="logger">Receives the one-time "key no longer used" notice; may be null.</param>
    /// <returns>The policy.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read Connectors:AllowInsecureHttp; force it false in every environment except Development and Test (CC-F11: a staging or custom-named environment must not send a credential over http).
    /// 2. Loopback is allowed only when the environment name is exactly Development.
    /// 3. The platform's own endpoints come from the host's own configuration (connection strings, Platform API and Broker addresses, listen URLs).
    /// 4. Retired keys, when present, are logged once by name; they change nothing.
    /// </remarks>
    public static BaseUrlPolicy Build(IConfiguration configuration, string environmentName, ILogger? logger = null)
    {
        LogRetiredKeys(configuration, logger);
        var allowHttp = configuration.GetValue<bool>("Connectors:AllowInsecureHttp")
            && BaseUrlPolicy.IsHttpTolerated(environmentName);
        return new BaseUrlPolicy(allowHttp, FixedDestinationProtections.IsDevelopment(environmentName), PlatformEndpointSet.FromSettings(configuration.AsEnumerable()));
    }

    /// <summary>Logs, once per call, the names of retired configuration keys that are present (never their values).</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="logger">The logger; null logs nothing.</param>
    /// <param name="extraKeys">More retired keys to look for (another component's).</param>
    public static void LogRetiredKeys(IConfiguration configuration, ILogger? logger, params string[] extraKeys)
    {
        if (logger is null)
        {
            return;
        }

        foreach (var key in RetiredKeys.Concat(extraKeys).Where(k => configuration.GetSection(k).Exists()))
        {
            logger.LogWarning("Configuration key {Key} is no longer used: outbound reach is limited by the approved connection's destination and the fixed protections, not by a list.", key);
        }
    }
}
