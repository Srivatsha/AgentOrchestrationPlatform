// File: ProviderKeyMaintenanceCommand.cs
// Operator command-line switches of the Platform API host for provider-key encryption maintenance. The platform has no
// platform-admin role (a tenant Admin may only act inside their own tenant), so rotation across all tenants is deliberately NOT
// an HTTP endpoint: it runs only when an operator starts this executable with a switch, using the same configuration
// (key-encryption keys, connection string) the host itself uses. The host does not start listening in this mode.
//
//   --provider-key-kek-counts     print how many encrypted provider-key rows sit under each key-encryption key id
//   --rotate-provider-keys        re-encrypt every row that is not on the active key, then print the counts
//                                 (optional --max-rows=N stops after N rows; a rerun continues)
//
// Output goes through NLog (counts and key-encryption key ids only). Exit code: 0 success, 1 rows remain on another key or
// some rows could not be decrypted, 2 bad arguments or a configuration/database failure. The run is audited by its log lines
// (time, counts) in the host's log files; the invoking operator is whoever can start the process.

using AgentPlatform.LlmGateway.Application.Interfaces;

namespace AgentPlatform.PlatformApi;

/// <summary>Runs the provider-key maintenance switches against a built host's services.</summary>
public static class ProviderKeyMaintenanceCommand
{
    /// <summary>The switch that prints per-key-id row counts.</summary>
    public const string CountsSwitch = "--provider-key-kek-counts";

    /// <summary>The switch that rotates rows to the active key.</summary>
    public const string RotateSwitch = "--rotate-provider-keys";

    /// <summary>Whether the command line asks for a maintenance mode.</summary>
    /// <param name="args">The process arguments.</param>
    /// <returns>True when either switch is present.</returns>
    public static bool IsRequested(string[] args) =>
        args.Contains(CountsSwitch, StringComparer.Ordinal) || args.Contains(RotateSwitch, StringComparer.Ordinal);

    /// <summary>Runs the requested maintenance mode.</summary>
    /// <param name="services">The built host's services (the host is not started).</param>
    /// <param name="args">The process arguments.</param>
    /// <returns>The process exit code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the optional --max-rows=N (a positive integer); anything else malformed exits 2.
    /// 2. Log the per-key-id counts (id, rows, whether this host holds the key).
    /// 3. With the rotate switch, rotate and log the result counts; exit 1 when rows remain or failed.
    /// 4. Any exception is logged (value-free) and exits 2.
    /// </remarks>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("ProviderKeyMaintenance");
        try
        {
            int? maxRows = null;
            var maxArg = args.FirstOrDefault(a => a.StartsWith("--max-rows=", StringComparison.Ordinal));
            if (maxArg is not null)
            {
                if (!int.TryParse(maxArg["--max-rows=".Length..], out var parsed) || parsed < 1)
                {
                    logger.LogError("--max-rows must be a positive integer.");
                    return 2;
                }

                maxRows = parsed;
            }

            var rotation = services.GetRequiredService<IProviderKeyRotationService>();
            foreach (var count in await rotation.CountByKekAsync(CancellationToken.None))
            {
                logger.LogInformation("Provider-key rows under key-encryption key id {KekId}: {Rows} (key configured on this host: {Configured}).", count.KekId, count.Rows, count.Configured);
            }

            if (!args.Contains(RotateSwitch, StringComparer.Ordinal))
            {
                return 0;
            }

            logger.LogWarning("Provider-key rotation started at {StartedAtUtc:O}.", DateTime.UtcNow);
            var result = await rotation.RotateAsync(maxRows, CancellationToken.None);
            logger.LogWarning(
                "Provider-key rotation ended at {EndedAtUtc:O}: active key id {ActiveKekId}, {Rotated} rotated, {SkippedConcurrent} skipped, {Failed} failed, {Remaining} remaining.",
                DateTime.UtcNow, result.ActiveKekId, result.Rotated, result.SkippedConcurrent, result.Failed, result.Remaining);
            return result.Remaining > 0 || result.Failed > 0 ? 1 : 0;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The provider-key maintenance command failed.");
            return 2;
        }
    }
}
