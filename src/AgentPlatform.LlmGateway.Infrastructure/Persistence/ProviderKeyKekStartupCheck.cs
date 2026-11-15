// File: ProviderKeyKekStartupCheck.cs
// A once-at-startup check, run in the background so a slow or unreachable database never delays or fails host startup:
// it counts stored provider-key rows per key-encryption key (KEK) id and logs at Error one line per id that this host does
// NOT hold (ids and counts only). Such rows cannot be decrypted here, so every call that needs them fails closed; the line
// tells the operator that a key was removed too early or a host is missing configuration. Nothing is changed.

using AgentPlatform.LlmGateway.Application.Interfaces;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Logs, at startup, how many provider-key rows sit under key-encryption key ids this host does not hold.</summary>
public sealed class ProviderKeyKekStartupCheck : BackgroundService
{
    private readonly IProviderKeyRotationService _rotation;
    private readonly ILogger<ProviderKeyKekStartupCheck> _logger;

    /// <summary>Creates the check.</summary>
    /// <param name="rotation">Counts rows per key-encryption key id.</param>
    /// <param name="logger">Receives the Error lines.</param>
    public ProviderKeyKekStartupCheck(IProviderKeyRotationService rotation, ILogger<ProviderKeyKekStartupCheck> logger)
    {
        _rotation = rotation;
        _logger = logger;
    }

    /// <summary>Runs the check once.</summary>
    /// <param name="stoppingToken">Host shutdown.</param>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => CheckAsync(stoppingToken);

    /// <summary>Counts rows per key id and logs one Error per id this host does not hold.</summary>
    /// <param name="ct">Cancellation.</param>
    /// <returns>A task that never faults: a database failure is logged at Warning and the check ends.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Count Encrypted rows per KekId (both tables).
    /// 2. For every id with Configured = false, log Error with the id and the row count (never a key, row id or tenant).
    /// 3. A failure to count (database unavailable) is a Warning; startup is never blocked.
    /// </remarks>
    public async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            foreach (var count in await _rotation.CountByKekAsync(ct).ConfigureAwait(false))
            {
                if (!count.Configured)
                {
                    _logger.LogError(
                        "{Rows} provider-key rows are encrypted under key-encryption key id {KekId}, which is not configured on this host; calls needing those keys will fail until that key is configured again.",
                        count.Rows, count.KekId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The provider-key key-encryption key startup check could not read the key tables.");
        }
    }
}
