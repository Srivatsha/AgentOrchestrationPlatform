// File: PlatformEndpointAddressRefresher.cs
// SE-D05 (build-destination-simplification, revision cycle 1): keeps the ADDRESS snapshot of the host's PlatformEndpointSet current, so every engine can refuse the platform's own endpoints by
// resolved address and port (an IP literal or another alias of a platform server), not only by name. Like the S1 fingerprint source, it resolves at start-up and refreshes periodically:
//   * every endpoint NAME of the set is resolved through DNS (each answer keeps the endpoint's port, or "every port" for a database host with a named instance);
//   * for every wildcard listen URL port (*, +, 0.0.0.0, [::]) the host's own unicast interface addresses are added on that port.
// A failure (one name or the whole cycle) is logged by exception TYPE only (never a name, an address or a message) and keeps the previous snapshot for that cycle's failed part; the IP-literal
// endpoints are always in the snapshot. There is no setting that switches this off; the refresh period is fixed in code.

using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Resolves the platform's own endpoints to addresses at start-up and every few minutes.</summary>
public sealed class PlatformEndpointAddressRefresher : BackgroundService
{
    /// <summary>How often the snapshot is refreshed (fixed in code).</summary>
    public static readonly TimeSpan RefreshPeriod = TimeSpan.FromMinutes(5);

    private readonly PlatformEndpointSet _endpoints;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly Func<IEnumerable<IPAddress>> _interfaceAddresses;
    private readonly ILogger<PlatformEndpointAddressRefresher> _logger;

    /// <summary>Creates the refresher over the system resolver and the machine's network interfaces.</summary>
    /// <param name="endpoints">The host's shared endpoint set (the one every egress policy of the host reads).</param>
    /// <param name="logger">Logs failure types only.</param>
    public PlatformEndpointAddressRefresher(PlatformEndpointSet endpoints, ILogger<PlatformEndpointAddressRefresher> logger)
        : this(endpoints, logger, (host, ct) => Dns.GetHostAddressesAsync(host, ct), LocalInterfaceAddresses)
    {
    }

    /// <summary>Creates the refresher with replaceable resolution (tests).</summary>
    /// <param name="endpoints">The host's shared endpoint set.</param>
    /// <param name="logger">Logs failure types only.</param>
    /// <param name="resolve">Resolves a name to addresses.</param>
    /// <param name="interfaceAddresses">Lists the host's own unicast addresses.</param>
    public PlatformEndpointAddressRefresher(
        PlatformEndpointSet endpoints, ILogger<PlatformEndpointAddressRefresher> logger, Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IEnumerable<IPAddress>> interfaceAddresses)
    {
        _endpoints = endpoints;
        _logger = logger;
        _resolve = resolve;
        _interfaceAddresses = interfaceAddresses;
    }

    /// <summary>Runs one refresh now and publishes the snapshot.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start from the previous snapshot's entries for each name (so a failed lookup keeps what was known).
    /// 2. Resolve each endpoint name; success replaces that name's addresses (with its port, or every port); a failure is logged by type and keeps the old ones.
    /// 3. Add the host's own interface addresses for every wildcard listen port (a failure is logged by type).
    /// 4. Publish the union atomically (the set always keeps its IP-literal endpoints).
    /// </remarks>
    public async Task RefreshOnceAsync(CancellationToken cancellationToken)
    {
        var collected = new List<(IPAddress Address, int? Port)>();
        var byName = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (host, port) in _endpoints.NamesToResolve)
        {
            if (!byName.TryGetValue(host, out var answers))
            {
                try
                {
                    answers = await _resolve(host, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("A platform endpoint name could not be resolved ({FailureType}); the previous addresses are kept for it.", ex.GetType().Name);
                    answers = _previous.TryGetValue(host, out var kept) ? kept : Array.Empty<IPAddress>();
                }

                byName[host] = answers;
            }

            collected.AddRange(answers.Select(a => (a, port)));
        }

        if (_endpoints.WildcardListenPorts.Count > 0)
        {
            try
            {
                var own = _interfaceAddresses().ToArray();
                foreach (var port in _endpoints.WildcardListenPorts)
                {
                    collected.AddRange(own.Select(a => (a, (int?)port)));
                }
            }
            catch (Exception ex) when (ex is NetworkInformationException or SocketException or InvalidOperationException or PlatformNotSupportedException)
            {
                _logger.LogWarning("The host's interface addresses could not be read ({FailureType}).", ex.GetType().Name);
            }
        }

        _previous = byName;
        _endpoints.UpdateResolvedAddresses(collected);
    }

    /// <summary>The last answers per name (kept for a name whose next lookup fails).</summary>
    private IReadOnlyDictionary<string, IPAddress[]> _previous = new Dictionary<string, IPAddress[]>(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc/>
    /// <remarks>Steps: refresh once at start-up, then every <see cref="RefreshPeriod"/> until the host stops; an unexpected failure of a cycle is logged by type and the loop goes on.</remarks>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(RefreshPeriod);
        do
        {
            try
            {
                await RefreshOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("The platform endpoint address refresh failed ({FailureType}); the previous snapshot is kept.", ex.GetType().Name);
            }
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Waits for the next tick; false when the host is stopping.</summary>
    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The machine's unicast addresses on interfaces that are up.</summary>
    private static IEnumerable<IPAddress> LocalInterfaceAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .ToArray();
}
