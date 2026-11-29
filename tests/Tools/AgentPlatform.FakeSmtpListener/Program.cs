// File: Program.cs
// A standalone fake SMTP listener for the owner's side-port testing of the "Send email" workflow step and the connection page's "Send a test email to me" (build-send-email-step).
// It is a test tool: it lives under tests/Tools, is not product code, and prints to the console on purpose (the architecture tests that forbid Console output scan src only).
//
// WHAT IT DOES
//   * Listens on 127.0.0.1 on the port you pass (a 62xx side port; any port from 62000 to 62999 is accepted, so it can never take a platform or demo-lab port).
//   * Speaks STARTTLS (default, like port 587) or implicit TLS (like port 465) with a self-signed certificate generated at start; a new certificate every run.
//   * Accepts AUTH PLAIN and AUTH LOGIN with ANY user name and password.
//   * Writes every message it accepts to the output folder as <n>-<time>.eml (the raw message, headers and body) plus <n>-<time>.envelope.txt (envelope sender and recipients, as the server saw them,
//     so a Bcc recipient is visible there even though it never appears in the message).
//   * Prints the SPKI SHA-256 pin of the certificate to stdout as "PinnedSpkiSha256=<64 hex characters>".
//
// HOW TO POINT THE RUNNER AT IT (the Runner dials the SMTP host and port of the connection's APPROVED send details, so there is no allow-list to set: EmailIntake:AllowedServers and
// EmailIntake:AllowedPorts are retired)
//   1. Start the Runner in the Development environment with these two settings (environment variables use double underscores):
//        EmailIntake__Development__AllowLoopback=true
//        EmailIntake__Development__PinnedSpkiSha256=<the pin this tool printed>
//      Both are refused in any other environment, and the pin changes every time this tool starts, so restart the Runner (or change the setting) after restarting the tool.
//   2. On the mailbox connection, turn on "This connection can send email" with SMTP server 127.0.0.1, the port you passed, security "startTls" (or "implicitTls" with --mode implicit) and any
//      Send as address; have it approved by a second person like any connection change. Link the connection to a project with the Send permission for a workflow, or use "Send a test email to me".
//   3. The connection's own login in the vault can hold any username and password: this tool accepts them all.
//
// USAGE
//   dotnet run --project tests/Tools/AgentPlatform.FakeSmtpListener -- --port 62591 [--mode starttls|implicit] [--out <folder>]
//   Press Ctrl+C to stop.

using System.Globalization;
using System.Text;
using AgentPlatform.EmailIntake.Tests;

return await ListenerProgram.RunAsync(args).ConfigureAwait(false);

/// <summary>Parses the arguments, starts the listener, and writes accepted messages to a folder until Ctrl+C.</summary>
internal static class ListenerProgram
{
    private const int MinPort = 62000;
    private const int MaxPort = 62999;

    /// <summary>Runs the tool.</summary>
    /// <param name="args">--port N (required, 62000 to 62999), --mode starttls or implicit (default starttls), --out folder (default ./received-mail).</param>
    /// <returns>0 after a clean stop, 2 for a bad argument.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the arguments; anything unknown, a port outside 62000 to 62999 or a mode that is not starttls or implicit prints the usage and returns 2.
    /// 2. Create the output folder and start the listener with any login accepted and a callback that writes each message.
    /// 3. Print the pin, the address and the Runner settings; wait for Ctrl+C; stop the listener.
    /// </remarks>
    public static async Task<int> RunAsync(string[] args)
    {
        int? port = null;
        var implicitTls = false;
        var folder = Path.Combine(Environment.CurrentDirectory, "received-mail");
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--port" when value is not null && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed):
                    port = parsed;
                    i++;
                    break;
                case "--mode" when value is "starttls" or "implicit":
                    implicitTls = value == "implicit";
                    i++;
                    break;
                case "--out" when !string.IsNullOrWhiteSpace(value):
                    folder = Path.GetFullPath(value);
                    i++;
                    break;
                default:
                    return Usage($"Unknown or incomplete argument: {args[i]}");
            }
        }

        if (port is null or < MinPort or > MaxPort)
        {
            return Usage($"--port is required and must be from {MinPort} to {MaxPort}.");
        }

        Directory.CreateDirectory(folder);
        var counter = 0;
        await using var server = new FakeSmtpServer(port.Value, implicitTls) { AcceptAnyLogin = true };
        server.OnReceived = mail =>
        {
            var n = Interlocked.Increment(ref counter);
            var stem = Path.Combine(folder, $"{n:D4}-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
            File.WriteAllText(stem + ".eml", mail.Data, Encoding.UTF8);
            File.WriteAllText(stem + ".envelope.txt", $"MAIL FROM: {mail.MailFrom}{Environment.NewLine}RCPT TO: {string.Join(", ", mail.Recipients)}{Environment.NewLine}AUTH user: {mail.AuthenticatedUser}{Environment.NewLine}", Encoding.UTF8);
            Console.WriteLine($"Message {n} accepted for {string.Join(", ", mail.Recipients)}; written to {stem}.eml");
        };

        Console.WriteLine($"PinnedSpkiSha256={server.SpkiSha256}");
        Console.WriteLine($"Listening on 127.0.0.1:{server.Port} ({(implicitTls ? "implicit TLS, use security implicitTls" : "STARTTLS, use security startTls")}); any login is accepted; messages go to {folder}");
        Console.WriteLine("Runner settings (Development only): EmailIntake__Development__AllowLoopback=true and EmailIntake__Development__PinnedSpkiSha256=<the pin above>");
        Console.WriteLine("Press Ctrl+C to stop.");

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C: stop below
        }

        Console.WriteLine($"Stopped after {Volatile.Read(ref counter)} message(s).");
        return 0;
    }

    /// <summary>Prints the usage and a reason.</summary>
    /// <param name="reason">Why the arguments were refused.</param>
    /// <returns>2.</returns>
    private static int Usage(string reason)
    {
        Console.Error.WriteLine(reason);
        Console.Error.WriteLine("Usage: FakeSmtpListener --port <62000-62999> [--mode starttls|implicit] [--out <folder>]");
        return 2;
    }
}
