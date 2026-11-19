// File: Program.cs. Command line of the demo lab scorer.
//   score --manifest <manifest.json> --outcomes <outcomes.json> [--summary <summary.json>]
//   score --manifest <manifest.json> --from-payments [--connection <cs>] [--summary <summary.json>]
// Prints the accuracy report and optionally writes the machine-readable summary JSON. --from-payments reads ap.ApprovedPayments with
// --connection or env DEMOLAB_ERP_CONNECTION (the read-only login). Exit code 0 on success, 2 on bad usage, 1 on a failure.
using System.Text.Json;
using AgentPlatform.DemoLab.Scoring;

return await Cli.RunAsync(args);

/// <summary>Entry logic for the scorer.</summary>
internal static class Cli
{
    /// <summary>Writes a line of user-facing CLI output (the one place this tool prints).</summary>
    private static void Say(string text) => Console.Out.WriteLine(text);

    /// <summary>
    /// Runs the score command.
    /// Steps: parse options; load the manifest; load outcomes from the file or the payments table; score; print the report; write the
    /// summary JSON when asked. Failures print a short message (never a connection string) and return 1.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] != "score")
        {
            Say("Usage: score --manifest <manifest.json> (--outcomes <outcomes.json> | --from-payments [--connection <cs>]) [--summary <summary.json>]");
            return 2;
        }
        var opts = args.Skip(1).ToList();
        string? Opt(string name) { var i = opts.IndexOf(name); return i >= 0 && i + 1 < opts.Count ? opts[i + 1] : null; }
        var manifestPath = Opt("--manifest");
        var outcomesPath = Opt("--outcomes");
        var fromPayments = opts.Contains("--from-payments");
        if (string.IsNullOrWhiteSpace(manifestPath) || (string.IsNullOrWhiteSpace(outcomesPath) == !fromPayments))
        {
            Say("Give --manifest and exactly one of --outcomes <file> or --from-payments.");
            return 2;
        }
        try
        {
            var manifest = ScoringIo.LoadManifest(manifestPath);
            List<RunOutcome> outcomes;
            if (fromPayments)
            {
                var connection = Opt("--connection") ?? Environment.GetEnvironmentVariable("DEMOLAB_ERP_CONNECTION");
                if (string.IsNullOrWhiteSpace(connection)) { Say("Missing connection: pass --connection or set DEMOLAB_ERP_CONNECTION."); return 2; }
                outcomes = await ScoringIo.LoadPaymentsAsync(connection, manifest);
            }
            else outcomes = ScoringIo.LoadOutcomes(outcomesPath!);

            var summary = OutcomeScorer.Score(manifest, outcomes);
            Say(OutcomeScorer.Render(summary));
            var summaryPath = Opt("--summary");
            if (!string.IsNullOrWhiteSpace(summaryPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(summaryPath))!);
                File.WriteAllText(summaryPath, JsonSerializer.Serialize(summary, ScoringIo.Json));
                Say($"Summary written to {Path.GetFullPath(summaryPath)}");
            }
            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException or Microsoft.Data.SqlClient.SqlException)
        {
            Say($"Failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
}
