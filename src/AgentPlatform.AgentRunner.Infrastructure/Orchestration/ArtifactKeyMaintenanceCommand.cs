// File: ArtifactKeyMaintenanceCommand.cs
// Operator command-line switches of the Runner host for artifact key maintenance (build-connector-framework Q5, C38). Rotation is a deliberate operator
// act, not an HTTP endpoint: it runs only when an operator starts the Runner executable with a switch, using the same configuration (key-encryption keys,
// connection string) the host itself uses. The host does not start its worker loops in this mode.
//
//   --artifact-kek-counts                print how many Committed artifacts sit under each key-encryption key id
//   --rewrap-artifact-keys [--max-rows=N]  re-wrap the data key of every row not on the active KEK (SQL only; no object is rewritten), then print the counts
//
// Rotation steps for the operator: add the new KEK to Artifacts:Encryption:KeyEncryptionKeys, set ActiveKeyEncryptionKeyId to it, restart hosts, run
// --rewrap-artifact-keys until it reports no rows left, check --artifact-kek-counts shows zero rows for the old id, then remove the old KEK. A row whose
// KEK this host does not hold is reported as an error (never skipped silently, never read as plaintext).
//
// Output goes through NLog (counts and key ids only). Exit code: 0 success, 1 rows remain on another key or some rows failed, 2 bad arguments or no
// artifact backend configured.

using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Runs the artifact key maintenance switches against a built host's services.</summary>
public static class ArtifactKeyMaintenanceCommand
{
    /// <summary>The switch that prints per-key-id row counts.</summary>
    public const string CountsSwitch = "--artifact-kek-counts";

    /// <summary>The switch that re-wraps rows onto the active key.</summary>
    public const string RewrapSwitch = "--rewrap-artifact-keys";

    /// <summary>Whether the command line asks for a maintenance mode.</summary>
    /// <param name="args">The process arguments.</param>
    /// <returns>True when either switch is present.</returns>
    public static bool IsRequested(string[] args) =>
        args.Contains(CountsSwitch, StringComparer.Ordinal) || args.Contains(RewrapSwitch, StringComparer.Ordinal);

    /// <summary>Runs the requested switch.</summary>
    /// <param name="services">The built host's services.</param>
    /// <param name="args">The process arguments.</param>
    /// <returns>The process exit code.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Require a configured artifact backend (otherwise exit code 2).
    /// 2. For the re-wrap switch, read the optional --max-rows=N, re-wrap, and log changed and failed counts.
    /// 3. Log the rows per KEK id; exit 1 when rows remain on another key or any row failed.
    /// </remarks>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("ArtifactKeyMaintenance");
        var metadata = services.GetService<IArtifactMetadataStore>();
        var ring = services.GetService<KeyRing>();
        if (metadata is null || ring is null)
        {
            logger.LogError("No artifact backend is configured (Artifacts:Backend); nothing to maintain.");
            return 2;
        }

        var failed = 0;
        if (args.Contains(RewrapSwitch, StringComparer.Ordinal))
        {
            var maxRows = int.MaxValue;
            var option = args.FirstOrDefault(a => a.StartsWith("--max-rows=", StringComparison.Ordinal));
            if (option is not null && (!int.TryParse(option["--max-rows=".Length..], out maxRows) || maxRows < 1))
            {
                logger.LogError("--max-rows must be a positive integer.");
                return 2;
            }

            var result = await services.GetRequiredService<ArtifactKeyRewrapService>().RewrapAsync(maxRows, null, CancellationToken.None).ConfigureAwait(false);
            failed = result.Failed;
            logger.LogInformation("Re-wrap: {Changed} row(s) changed, {Failed} failed, active key {ActiveKek}.", result.Changed, result.Failed, ring.ActiveKekId);
        }

        var counts = await metadata.CountByKekAsync(CancellationToken.None).ConfigureAwait(false);
        foreach (var (kek, rows) in counts.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            logger.LogInformation("Key {Kek}: {Rows} committed artifact(s){Active}.", kek, rows, kek == ring.ActiveKekId ? " (active)" : string.Empty);
        }

        return failed > 0 || counts.Keys.Any(k => k != ring.ActiveKekId) ? 1 : 0;
    }
}
