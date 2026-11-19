// File: Program.cs. Command line for the demo lab ERP database tool.
//   seed [--reset] [--connection <cs>] [--seed N]   create schema and load deterministic data
//   readonly-login [--connection <cs>]              create the demolab_reader login (password from DEMOLAB_READER_PASSWORD)
//   payments-login [--connection <cs>]              create the demolab_payments_writer login (INSERT and SELECT on ap.ApprovedPayments only;
//                                                   password from DEMOLAB_PAYMENTS_WRITER_PASSWORD or demolab.env)
//   secrets                                         create demo-lab/.local/demolab.env with generated secrets; prints its path
// Admin connection: --connection or env DEMOLAB_ERP_ADMIN_CONNECTION. Development only.
using AgentPlatform.DemoLab.ErpDb;

return await Cli.RunAsync(args);

/// <summary>Entry logic for the ERP database tool.</summary>
internal static class Cli
{
    /// <summary>Writes a line of user-facing CLI output (the one place this tool prints).</summary>
    private static void Say(string text) => Console.Out.WriteLine(text);

    /// <summary>
    /// Dispatches the command.
    /// Steps: parse the command and options, resolve the admin connection, run, map failures to exit code 1 with a
    /// message that never includes the connection string or passwords.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0) { Say("Usage: seed [--reset] | readonly-login | payments-login | secrets  [--connection <cs>] [--seed N]"); return 2; }
        var opts = args.Skip(1).ToList();
        string? Opt(string name) { var i = opts.IndexOf(name); return i >= 0 && i + 1 < opts.Count ? opts[i + 1] : null; }
        var connection = Opt("--connection") ?? Environment.GetEnvironmentVariable("DEMOLAB_ERP_ADMIN_CONNECTION");
        try
        {
            switch (args[0])
            {
                case "secrets":
                    Say(LocalSecrets.EnsureFile(LocalSecrets.FindRoot()));
                    return 0;
                case "seed":
                    if (string.IsNullOrWhiteSpace(connection)) { Say("Missing connection: pass --connection or set DEMOLAB_ERP_ADMIN_CONNECTION."); return 2; }
                    var seed = int.TryParse(Opt("--seed"), out var s) ? s : ErpDataGenerator.DefaultSeed;
                    var loaded = await ErpSeeder.SeedAsync(connection, opts.Contains("--reset"), seed);
                    Say(loaded ? "ERP lab data loaded." : "ERP lab already seeded (use --reset to recreate).");
                    return 0;
                case "readonly-login":
                    if (string.IsNullOrWhiteSpace(connection)) { Say("Missing connection: pass --connection or set DEMOLAB_ERP_ADMIN_CONNECTION."); return 2; }
                    var password = Environment.GetEnvironmentVariable("DEMOLAB_READER_PASSWORD");
                    if (string.IsNullOrEmpty(password))
                    {
                        var file = LocalSecrets.EnsureFile(LocalSecrets.FindRoot());
                        password = LocalSecrets.Read(file)["DEMOLAB_READER_PASSWORD"];
                    }
                    // Optional env DEMOLAB_READER_LOGIN picks a test-suffixed login name (side-port labs); validated in the seeder.
                    await ErpSeeder.CreateReadOnlyLoginAsync(connection, password, Environment.GetEnvironmentVariable("DEMOLAB_READER_LOGIN") is { Length: > 0 } rl ? rl : ErpSeeder.ReaderLogin);
                    Say("Read-only login " + (Environment.GetEnvironmentVariable("DEMOLAB_READER_LOGIN") is { Length: > 0 } rn ? rn : ErpSeeder.ReaderLogin) + " is ready.");
                    return 0;
                case "payments-login":
                    if (string.IsNullOrWhiteSpace(connection)) { Say("Missing connection: pass --connection or set DEMOLAB_ERP_ADMIN_CONNECTION."); return 2; }
                    var writerPassword = Environment.GetEnvironmentVariable("DEMOLAB_PAYMENTS_WRITER_PASSWORD");
                    if (string.IsNullOrEmpty(writerPassword))
                    {
                        var file = LocalSecrets.EnsureFile(LocalSecrets.FindRoot());
                        writerPassword = LocalSecrets.Read(file)["DEMOLAB_PAYMENTS_WRITER_PASSWORD"];
                    }
                    // Optional env DEMOLAB_PAYMENTS_WRITER_LOGIN picks a test-suffixed login name (side-port labs); validated in the seeder.
                    await ErpSeeder.CreatePaymentsWriterLoginAsync(connection, writerPassword, Environment.GetEnvironmentVariable("DEMOLAB_PAYMENTS_WRITER_LOGIN") is { Length: > 0 } wl ? wl : ErpSeeder.PaymentsWriterLogin);
                    Say("Payments writer login " + (Environment.GetEnvironmentVariable("DEMOLAB_PAYMENTS_WRITER_LOGIN") is { Length: > 0 } wn ? wn : ErpSeeder.PaymentsWriterLogin) + " is ready (INSERT and SELECT on ap.ApprovedPayments only).");
                    return 0;
                default:
                    Say($"Unknown command '{args[0]}'."); return 2;
            }
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or ArgumentException or InvalidOperationException)
        {
            Say($"Failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }
}
