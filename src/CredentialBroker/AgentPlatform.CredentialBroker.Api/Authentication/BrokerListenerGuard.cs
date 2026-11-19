// File: BrokerListenerGuard.cs
// The Credential Broker's transport guard (build-connector-credentials, CC-F01). The lease response carries the secret and every request carries a
// replayable service token, so outside Development and Test the Broker refuses to start when it is configured to listen on plain HTTP on anything but a
// loopback address (a sidecar or TLS-terminating proxy on the same host is the supported plain-http shape). It reads the endpoint settings the host would
// bind (Kestrel:Endpoints:*:Url, Urls / ASPNETCORE_URLS, and the port-only http_ports / ASPNETCORE_HTTP_PORTS, which bind every interface). Mutual TLS or
// a service mesh in front of the Broker is deployment configuration (docs/secrets.md); this guard is the floor the code itself enforces.

namespace AgentPlatform.CredentialBroker.Api.Authentication;

using Microsoft.Extensions.Configuration;

/// <summary>Start-up check that the Broker does not listen on plain HTTP on a non-loopback address outside Development and Test.</summary>
public static class BrokerListenerGuard
{
    /// <summary>Validates the configured listeners for the environment.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <exception cref="InvalidOperationException">A plain-HTTP listener on a non-loopback address is configured outside Development and Test.</exception>
    /// <remarks>
    /// Steps:
    /// 1. In Development and Test return (plain http is the local default).
    /// 2. Collect the URLs from Kestrel:Endpoints:*:Url and from Urls / urls (semicolon separated).
    /// 3. Refuse any http URL whose host is not loopback (a wildcard host such as * + or 0.0.0.0 is not loopback).
    /// 4. Refuse any port-only HTTP setting (http_ports), which binds all interfaces.
    /// </remarks>
    public static void Validate(IConfiguration configuration, string environmentName)
    {
        if (string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
            || string.Equals(environmentName, "Test", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var urls = new List<string>();
        foreach (var endpoint in configuration.GetSection("Kestrel:Endpoints").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(endpoint["Url"]))
            {
                urls.Add(endpoint["Url"]!);
            }
        }

        foreach (var key in new[] { "Urls", "urls", "ASPNETCORE_URLS" })
        {
            var value = configuration[key];
            if (!string.IsNullOrWhiteSpace(value))
            {
                urls.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }
        }

        foreach (var url in urls)
        {
            if (!IsHttp(url, out var host))
            {
                continue;
            }

            if (!IsLoopbackHost(host))
            {
                throw new InvalidOperationException(
                    "The Credential Broker must not listen on plain HTTP on a non-loopback address outside Development: a lease response (the secret) and the service token would cross the network in clear. Bind https, or http on loopback behind a TLS-terminating proxy.");
            }
        }

        foreach (var key in new[] { "http_ports", "HTTP_PORTS", "ASPNETCORE_HTTP_PORTS" })
        {
            if (!string.IsNullOrWhiteSpace(configuration[key]))
            {
                throw new InvalidOperationException(
                    "The Credential Broker must not use the port-only HTTP setting (it binds every interface) outside Development; configure an https endpoint or a loopback http endpoint.");
            }
        }
    }

    /// <summary>Tells whether a Kestrel URL is plain http and extracts its host.</summary>
    /// <param name="url">The configured URL, possibly with a wildcard host.</param>
    /// <param name="host">The host part, lower-case.</param>
    /// <returns>True for an http (not https) URL.</returns>
    private static bool IsHttp(string url, out string host)
    {
        host = string.Empty;
        var schemeEnd = url.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0 || !url[..schemeEnd].Equals("http", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = url[(schemeEnd + 3)..];
        var slash = rest.IndexOf('/');
        var authority = slash >= 0 ? rest[..slash] : rest;
        if (authority.StartsWith('['))
        {
            var close = authority.IndexOf(']');
            host = close > 0 ? authority[..(close + 1)].ToLowerInvariant() : authority.ToLowerInvariant();
        }
        else
        {
            var colon = authority.LastIndexOf(':');
            host = (colon >= 0 ? authority[..colon] : authority).ToLowerInvariant();
        }

        return true;
    }

    /// <summary>Tells whether a host token is a loopback address or the name localhost.</summary>
    /// <param name="host">The host token (lower-case, brackets kept for IPv6).</param>
    /// <returns>True for localhost, 127.x.x.x and [::1].</returns>
    private static bool IsLoopbackHost(string host)
    {
        if (host == "localhost" || host == "[::1]")
        {
            return true;
        }

        return System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);
    }
}
