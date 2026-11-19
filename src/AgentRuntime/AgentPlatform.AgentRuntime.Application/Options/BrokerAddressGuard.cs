// File: BrokerAddressGuard.cs
// The transport guard for the address of the Credential Broker (build-connector-credentials, CC-F01). A lease response carries the secret and every request
// carries a replayable Broker service token, so outside Development the Runner and the Agent Runtime refuse to start with a Broker address that is not https,
// unless the host is loopback (a sidecar or a same-host process; nothing crosses a network). The same rule SecretHttp.RequireSecureAddress applies to a vault.
// Mutual TLS or a service mesh in front of the Broker is the deployment's concern (docs/secrets.md); this guard is the floor the code itself enforces.

namespace AgentPlatform.AgentRuntime.Application.Options;

/// <summary>Start-up check of the configured Credential Broker base address.</summary>
public static class BrokerAddressGuard
{
    /// <summary>Validates the Broker base address for the given environment.</summary>
    /// <param name="address">The configured address (CredentialBrokerBaseAddress).</param>
    /// <param name="environmentName">The host environment name; Development and Test may use plain http to any host.</param>
    /// <param name="setting">The configuration key, for the error text.</param>
    /// <returns>The validated absolute URI.</returns>
    /// <exception cref="InvalidOperationException">Relative or embedded credentials; or, outside Development and Test, http to a non-loopback host or another scheme.</exception>
    /// <remarks>
    /// Steps:
    /// 1. The address must be an absolute http or https URL with no user info (always).
    /// 2. In Development and Test any such address is allowed.
    /// 3. Elsewhere https is required; plain http is allowed only when the host is loopback.
    /// </remarks>
    public static Uri Require(string? address, string environmentName, string setting)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new InvalidOperationException($"{setting} must be an absolute http(s) URL with no credentials in it.");
        }

        if (IsRelaxedEnvironment(environmentName) || uri.Scheme == Uri.UriSchemeHttps || uri.IsLoopback)
        {
            return uri;
        }

        throw new InvalidOperationException(
            $"{setting} must be https outside Development: a credential lease response and the Broker service token must not cross a network in clear (plain http is allowed only to a loopback host).");
    }

    /// <summary>Whether the environment is one of the two where plain http to any host is tolerated.</summary>
    /// <param name="environmentName">The environment name.</param>
    /// <returns>True for Development and Test.</returns>
    public static bool IsRelaxedEnvironment(string? environmentName) =>
        string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, "Test", StringComparison.OrdinalIgnoreCase);
}
