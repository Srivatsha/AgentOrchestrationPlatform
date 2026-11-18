// File: Program.cs. Command line of the demo lab invoice generator.
//   generate --count N --out <dir> [--seed S] [--mix clean=50,price_mismatch=15,...] [--batch TOKEN] [--connection <cs>]
// Reads the ERP through env DEMOLAB_ERP_CONNECTION (or --connection), writes <VENDORCODE>_<INVNO>.pdf files and manifest.json.
// Same seed, mix, batch and ERP data give byte-identical output. Use --batch (or another --seed) so repeated runs never
// collide on invoice numbers. Development only.
using AgentPlatform.DemoLab.InvoiceGenerator;

return await Cli.RunAsync(args);

/// <summary>Entry logic for the generator.</summary>
internal static class Cli
{
    /// <summary>Writes a line of user-facing CLI output (the one place this tool prints).</summary>
    private static void Say(string text) => Console.Out.WriteLine(text);

    /// <summary>
    /// Runs the generate command.
    /// Steps: parse and validate options, load the ERP snapshot, plan and create invoices, write PDFs and the manifest,
    /// print a per-case summary. Errors print a short message (never the connection string) and return 1.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] != "generate")
        {
            Say("Usage: generate --count N --out <dir> [--seed S] [--mix clean=50,...] [--batch TOKEN] [--connection <cs>]");
            return 2;
        }
        var opts = args.Skip(1).ToList();
        string? Opt(string name) { var i = opts.IndexOf(name); return i >= 0 && i + 1 < opts.Count ? opts[i + 1] : null; }
        try
        {
            if (!int.TryParse(Opt("--count"), out var count) || count < 1 || count > 1000) { Say("--count must be between 1 and 1000."); return 2; }
            var outDir = Opt("--out");
            if (string.IsNullOrWhiteSpace(outDir)) { Say("--out <dir> is required."); return 2; }
            var seed = int.TryParse(Opt("--seed"), out var s) ? s : 1;
            var batch = Opt("--batch") ?? $"B{seed}";
            if (!System.Text.RegularExpressions.Regex.IsMatch(batch, "^[A-Za-z0-9]{1,12}$")) { Say("--batch must be 1 to 12 letters or digits."); return 2; }
            var connection = Opt("--connection") ?? Environment.GetEnvironmentVariable("DEMOLAB_ERP_CONNECTION");
            if (string.IsNullOrWhiteSpace(connection)) { Say("Missing connection: pass --connection or set DEMOLAB_ERP_CONNECTION."); return 2; }

            var mix = InvoiceFactory.ParseMix(Opt("--mix") ?? InvoiceFactory.DefaultMix);
            var snapshot = await ErpSnapshot.LoadAsync(connection);
            var written = await GeneratorRun.WriteAsync(snapshot, count, seed, mix, batch, outDir);
            foreach (var g in written.GroupBy(w => w.CaseType)) Say($"{g.Key}: {g.Count()}");
            Say($"Wrote {written.Count} invoices and manifest.json to {Path.GetFullPath(outDir)} (batch {batch}).");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Microsoft.Data.SqlClient.SqlException or IOException)
        {
            Say($"Failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
}
