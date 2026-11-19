// File: GreenMail.cs
// [IMAP] test support: a GreenMail container of the tests' own (name email-intake-greenmail-test, 127.0.0.1:6894 IMAPS and 6826 SMTP; separate from the
// owner's scripts/email-test-server.ps1 container on 6893/6825), a minimal raw IMAP-over-TLS client to seed and inspect mailboxes without any mail library,
// and ImapFactAttribute, which marks an [IMAP] test Skipped WITH THE REASON when Docker is not available (never silently passed).
// The test users carry fixed MARKER passwords so the secret-sink tests (EI-C12) can scan every sink for them.

using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AgentPlatform.EmailIntake.MailKit;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Skips an [IMAP] test with the reason when Docker cannot run GreenMail.</summary>
public sealed class ImapFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute and decides Skip once per process.</summary>
    public ImapFactAttribute()
    {
        if (GreenMailServer.UnavailableReason is { } reason)
        {
            Skip = "[IMAP] not run: " + reason;
        }
    }
}

/// <summary>The tests' GreenMail container.</summary>
public static class GreenMailServer
{
    /// <summary>The container name.</summary>
    public const string ContainerName = "email-intake-greenmail-test";

    /// <summary>The IMAPS host port.</summary>
    public const int ImapsPort = 6894;

    /// <summary>The SMTP host port.</summary>
    public const int SmtpPort = 6826;

    /// <summary>The main test user's login.</summary>
    public const string User = "intake@test.local";

    /// <summary>The main test user's MARKER password (EI-C12 scans for it).</summary>
    public const string MarkerPassword = "Marker-Pa55-EIC12-zq81";

    /// <summary>The second tenant's user.</summary>
    public const string OtherUser = "other@other.local";

    /// <summary>The second user's password.</summary>
    public const string OtherPassword = "Other-Pa55-zq82";

    private static readonly Lazy<string?> Availability = new(StartOrReuse, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Null when GreenMail is up; otherwise why not.</summary>
    public static string? UnavailableReason => Availability.Value;

    /// <summary>Starts the container when it is not running and waits for IMAPS to answer.</summary>
    /// <returns>Null on success, else the reason.</returns>
    /// <remarks>
    /// Steps:
    /// 1. docker info must succeed (else "Docker is not available").
    /// 2. Reuse a running container of this name; otherwise remove a stopped one and docker run greenmail/standalone with SMTP and IMAPS only, bound to 127.0.0.1.
    /// 3. Wait up to 60 s for a TLS handshake on the IMAPS port.
    /// </remarks>
    private static string? StartOrReuse()
    {
        if (Run("info --format {{.ServerVersion}}", 30_000).Exit != 0)
        {
            return "Docker is not available on this machine.";
        }

        var running = Run($"ps -q --filter name=^{ContainerName}$", 30_000).Output.Trim();
        if (running.Length == 0)
        {
            Run($"rm -f {ContainerName}", 30_000);
            var opts = "-Dgreenmail.setup.test.smtp -Dgreenmail.setup.test.imaps -Dgreenmail.hostname=0.0.0.0 "
                + $"-Dgreenmail.users={User.Split('@')[0]}:{MarkerPassword}@test.local,{OtherUser.Split('@')[0]}:{OtherPassword}@other.local -Dgreenmail.users.login=email";
            var run = Run($"run -d --name {ContainerName} -e \"GREENMAIL_OPTS={opts}\" -p 127.0.0.1:{SmtpPort}:3025 -p 127.0.0.1:{ImapsPort}:3993 greenmail/standalone:2.1.15", 180_000);
            if (run.Exit != 0)
            {
                return "docker run of GreenMail failed (exit " + run.Exit + ").";
            }
        }

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                LeafSpkiSha256();
                return null;
            }
            catch (Exception)
            {
                Thread.Sleep(500);
            }
        }

        return "GreenMail did not answer on 127.0.0.1:" + ImapsPort + " within 60 s.";
    }

    /// <summary>Reads the server's leaf certificate pin (SHA-256 of its SubjectPublicKeyInfo) over a TLS handshake that accepts any certificate.</summary>
    /// <returns>The pin.</returns>
    public static string LeafSpkiSha256()
    {
        using var tcp = new TcpClient();
        tcp.Connect(IPAddress.Loopback, ImapsPort);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        ssl.AuthenticateAsClient("localhost");
        return MailboxTlsPolicy.SpkiSha256(ssl.RemoteCertificate!);
    }

    /// <summary>Runs docker with arguments.</summary>
    private static (int Exit, string Output) Run(string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                p.Kill(true);
                return (-1, string.Empty);
            }

            return (p.ExitCode, output.Result);
        }
        catch (Exception)
        {
            return (-1, string.Empty);
        }
    }
}

/// <summary>A minimal raw IMAP-over-TLS client for seeding and inspecting test mailboxes (no mail library).</summary>
public sealed class RawImap : IDisposable
{
    private readonly TcpClient _tcp;
    private readonly SslStream _ssl;
    private int _tag;

    /// <summary>Connects and logs in.</summary>
    /// <param name="user">The login.</param>
    /// <param name="password">The password.</param>
    public RawImap(string user, string password)
    {
        _tcp = new TcpClient();
        _tcp.Connect(IPAddress.Loopback, GreenMailServer.ImapsPort);
        _ssl = new SslStream(_tcp.GetStream(), false, (_, _, _, _) => true);
        _ssl.AuthenticateAsClient("localhost");
        ReadLine();
        Command($"LOGIN \"{user}\" \"{password}\"");
    }

    /// <summary>Sends a command and returns every response line up to and including the tagged one.</summary>
    /// <param name="command">The command without tag.</param>
    /// <returns>The lines.</returns>
    public List<string> Command(string command)
    {
        var tag = "T" + Interlocked.Increment(ref _tag);
        Write(tag + " " + command + "\r\n");
        return ReadUntil(tag);
    }

    /// <summary>Appends a raw message to a folder (creating nothing).</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="raw">The raw message.</param>
    /// <returns>The tagged response line.</returns>
    public string Append(string folder, string raw)
    {
        var bytes = Encoding.UTF8.GetBytes(raw);
        var tag = "T" + Interlocked.Increment(ref _tag);
        Write($"{tag} APPEND \"{folder}\" {{{bytes.Length}}}\r\n");
        var cont = ReadLine();
        if (!cont.StartsWith('+'))
        {
            throw new InvalidOperationException("APPEND not accepted: " + cont);
        }

        _ssl.Write(bytes);
        Write("\r\n");
        return ReadUntil(tag).Last();
    }

    /// <summary>Returns the FETCH FLAGS lines of every message in a folder.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The flag lines.</returns>
    public List<string> Flags(string folder)
    {
        Command($"EXAMINE \"{folder}\"");
        return Command("UID FETCH 1:* (FLAGS)").Where(l => l.StartsWith("* ", StringComparison.Ordinal) && l.Contains("FETCH", StringComparison.Ordinal)).ToList();
    }

    /// <summary>Counts messages of a folder.</summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The EXISTS count.</returns>
    public int Count(string folder)
    {
        var lines = Command($"STATUS \"{folder}\" (MESSAGES)");
        var line = lines.FirstOrDefault(l => l.Contains("MESSAGES", StringComparison.Ordinal)) ?? "MESSAGES 0)";
        var digits = new string(line[(line.IndexOf("MESSAGES", StringComparison.Ordinal) + 9)..].TakeWhile(char.IsDigit).ToArray());
        return int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Empties a folder (flags every message deleted and expunges).</summary>
    /// <param name="folder">The folder.</param>
    public void Clear(string folder)
    {
        Command($"SELECT \"{folder}\"");
        Command("STORE 1:* +FLAGS.SILENT (\\Deleted)");
        Command("EXPUNGE");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try
        {
            Command("LOGOUT");
        }
        catch (Exception)
        {
        }

        _ssl.Dispose();
        _tcp.Dispose();
    }

    private void Write(string text) => _ssl.Write(Encoding.UTF8.GetBytes(text));

    private List<string> ReadUntil(string tag)
    {
        var lines = new List<string>();
        while (true)
        {
            var line = ReadLine();
            lines.Add(line);
            if (line.StartsWith(tag + " ", StringComparison.Ordinal))
            {
                return lines;
            }
        }
    }

    private string ReadLine()
    {
        var bytes = new List<byte>();
        while (true)
        {
            var b = _ssl.ReadByte();
            if (b < 0)
            {
                throw new IOException("Connection closed.");
            }

            if (b == '\n')
            {
                return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
            }

            bytes.Add((byte)b);
        }
    }
}

/// <summary>A fake IMAP server for negative tests: plain or TLS, records every byte the client sends, refuses every login.</summary>
public sealed class FakeImapServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2? _certificate;
    private readonly string _capability;
    private readonly StringBuilder _received = new();
    private readonly Task _loop;

    /// <summary>Starts the server on a free loopback port.</summary>
    /// <param name="capability">The capability line content.</param>
    /// <param name="certificate">A server certificate for implicit TLS, or null for plain TCP.</param>
    public FakeImapServer(string capability, X509Certificate2? certificate)
    {
        _capability = capability;
        _certificate = certificate;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    /// <summary>The port.</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Everything the client sent.</summary>
    public string Received
    {
        get
        {
            lock (_received)
            {
                return _received.ToString();
            }
        }
    }

    /// <summary>Creates a self-signed loopback certificate for the TLS variant.</summary>
    /// <returns>The certificate with its private key.</returns>
    public static X509Certificate2 CreateCertificate()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx));
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _listener.Stop();
        try
        {
            _loop.Wait(2000);
        }
        catch (Exception)
        {
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = Task.Run(() => ServeAsync(client));
            }
        }
        catch (Exception)
        {
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                if (_certificate is not null)
                {
                    var ssl = new SslStream(stream, false);
                    await ssl.AuthenticateAsServerAsync(_certificate).ConfigureAwait(false);
                    stream = ssl;
                }

                var reader = new StreamReader(stream, Encoding.ASCII);
                var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync($"* OK [CAPABILITY {_capability}] fake ready").ConfigureAwait(false);
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    lock (_received)
                    {
                        _received.Append(line).Append('\n');
                    }

                    var tag = line.Split(' ')[0];
                    var verb = line.Split(' ').ElementAtOrDefault(1)?.ToUpperInvariant();
                    switch (verb)
                    {
                        case "CAPABILITY":
                            await writer.WriteLineAsync($"* CAPABILITY {_capability}").ConfigureAwait(false);
                            await writer.WriteLineAsync($"{tag} OK done").ConfigureAwait(false);
                            break;
                        case "LOGOUT":
                            await writer.WriteLineAsync("* BYE").ConfigureAwait(false);
                            await writer.WriteLineAsync($"{tag} OK bye").ConfigureAwait(false);
                            return;
                        case "STARTTLS":
                            await writer.WriteLineAsync($"{tag} BAD not supported").ConfigureAwait(false);
                            break;
                        default:
                            await writer.WriteLineAsync($"{tag} NO [AUTHENTICATIONFAILED] refused").ConfigureAwait(false);
                            break;
                    }
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
