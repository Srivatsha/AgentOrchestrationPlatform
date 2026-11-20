// File: RelationalEngineSupport.cs
// Small collaborators of the Relational composition: the default details reader (a placeholder the SQL reader replaces), the startup check that stops
// a host with integrated security enabled outside Development (threat model R35), and the parser that finds the platform's own database endpoints in
// ConnectionStrings so the target policy refuses them whatever the allow-list says (R30).

using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Login;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AgentPlatform.RelationalEngine.Infrastructure.DependencyInjection;

/// <summary>The default details reader: knows no connection, so every call is CONNECTION_NOT_FOUND until the SQL reader (Data Dev) is registered.</summary>
public sealed class NotConfiguredConnectionDetailsReader : IRelationalConnectionDetailsReader
{
    /// <inheritdoc/>
    /// <remarks>Always returns null (the same answer a foreign or missing connection gets).</remarks>
    public Task<ConnectionDetails?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken) => Task.FromResult<ConnectionDetails?>(null);
}

/// <summary>The default login target reader: knows no connection (a login source that needs it then refuses every job login).</summary>
public sealed class NotConfiguredLoginTargetReader : IRelationalLoginTargetReader
{
    /// <inheritdoc/>
    /// <remarks>Always returns null.</remarks>
    public Task<RelationalLoginTarget?> FindAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken) => Task.FromResult<RelationalLoginTarget?>(null);
}

/// <summary>Stops the host at start when integrated security is enabled outside Development (R35).</summary>
public sealed class RelationalEngineStartupCheck : IHostedService
{
    private readonly RelationalEnvironment _environment;
    private readonly RelationalEngineOptions _options;

    /// <summary>Creates the check.</summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="options">Operator options.</param>
    public RelationalEngineStartupCheck(RelationalEnvironment environment, IOptions<RelationalEngineOptions> options)
    {
        _environment = environment;
        _options = options.Value;
    }

    /// <summary>Throws when RelationalEngine:AllowIntegratedSecurity is true and the environment is not exactly Development.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="InvalidOperationException">Integrated security is enabled outside Development (value-free message).</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_options.AllowIntegratedSecurity && !_environment.IsDevelopment)
        {
            throw new InvalidOperationException("RelationalEngine:AllowIntegratedSecurity is enabled outside the Development environment; the host refuses to start.");
        }

        return Task.CompletedTask;
    }

    /// <summary>Nothing to stop.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Finds host and port of the platform's own databases in the ConnectionStrings section without a database driver.</summary>
public static class PlatformEndpointParser
{
    /// <summary>Reads "Server=" or "Data Source=" from every connection string.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>Endpoints as "host" or "host:port" (a named instance gives its host part).</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each ConnectionStrings value split on ';' and find the Server, Data Source or Address key.
    /// 2. Drop a protocol prefix (tcp:), split "host,port", and keep the host before any backslash.
    /// </remarks>
    public static IEnumerable<string> FromConnectionStrings(IConfiguration configuration)
    {
        foreach (var entry in configuration.GetSection("ConnectionStrings").GetChildren())
        {
            var text = entry.Value;
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = part.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }

                var key = part[..equals].Trim();
                if (!key.Equals("Server", StringComparison.OrdinalIgnoreCase) && !key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) && !key.Equals("Address", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = part[(equals + 1)..].Trim();
                if (value.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase))
                {
                    value = value[4..];
                }

                var comma = value.IndexOf(',');
                var host = comma >= 0 ? value[..comma] : value;
                var backslash = host.IndexOf('\\');
                if (backslash >= 0)
                {
                    host = host[..backslash];
                }

                if (host.Length > 0)
                {
                    yield return comma >= 0 && int.TryParse(value[(comma + 1)..], out var port) ? $"{host}:{port}" : host;
                }
            }
        }
    }
}
