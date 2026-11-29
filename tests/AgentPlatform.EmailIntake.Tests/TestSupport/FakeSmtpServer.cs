// File: FakeSmtpServer.cs
// An in-process SMTP listener for the send-email tests (build-send-email-step Definition of Done): a TcpListener on loopback and a 62xx port, never the owner's demo lab (66xx) and never an
// external tool. It speaks enough ESMTP for the REAL MailKit adapter to run end to end against it: greeting, EHLO, STARTTLS (a self-signed certificate whose SPKI the test pins through the
// Development option) or implicit TLS from the first byte, AUTH PLAIN and AUTH LOGIN against one configured user, MAIL FROM, RCPT TO, DATA with dot-unstuffing, RSET and QUIT.
// It records every accepted message (envelope sender, envelope recipients, authenticated user, raw data) so a test can assert what really reached the server, including that Bcc never
// appears in the data. Behaviour switches: a refused recipient, a refused DATA, a connection dropped right after DATA is accepted, a wrong password, and (for the standalone listener tool
// tests/Tools/AgentPlatform.FakeSmtpListener, which links this one file) accepting ANY login and a callback for every accepted message. Loopback only; never used by product code.

using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AgentPlatform.EmailIntake.MailKit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>One message the fake server accepted.</summary>
/// <param name="MailFrom">The envelope sender.</param>
/// <param name="Recipients">The envelope recipients (To, Cc and Bcc all appear here).</param>
/// <param name="AuthenticatedUser">The user that authenticated, or null.</param>
/// <param name="Data">The raw message text (headers and body, dot-unstuffed).</param>
public sealed record ReceivedMail(string MailFrom, IReadOnlyList<string> Recipients, string? AuthenticatedUser, string Data);

/// <summary>A small SMTP server on loopback for tests.</summary>
public sealed class FakeSmtpServer : IAsyncDisposable
{
    /// <summary>The user name the server accepts.</summary>
    public const string User = "send-user";

    /// <summary>The password the server accepts (a marker, never a real secret).</summary>
    public const string Password = "marker-smtp-password-123";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate;
    private readonly bool _implicitTls;
    private readonly Task _loop;
    private readonly List<ReceivedMail> _received = new();
    private int _attempts;

    /// <summary>Starts a server.</summary>
    /// <param name="port">The 62xx port to listen on.</param>
    /// <param name="implicitTls">True to wrap every connection in TLS from the first byte.</param>
    public FakeSmtpServer(int port, bool implicitTls = false)
    {
        _implicitTls = implicitTls;
        _certificate = CreateCertificate();
        SpkiSha256 = MailboxTlsPolicy.SpkiSha256(_certificate);
        Port = port;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The port.</summary>
    public int Port { get; }

    /// <summary>The SPKI SHA-256 of the server certificate (the Development pin).</summary>
    public string SpkiSha256 { get; }

    /// <summary>The recipient address the server refuses with 550 (null: none).</summary>
    public string? RefuseRecipient { get; set; }

    /// <summary>True to accept ANY user name and password with 235 (the standalone listener tool sets it; the tests keep the one configured login).</summary>
    public bool AcceptAnyLogin { get; set; }

    /// <summary>Called after each accepted message is recorded (the standalone listener tool writes it to a folder); exceptions it throws are swallowed.</summary>
    public Action<ReceivedMail>? OnReceived { get; set; }

    /// <summary>True to answer DATA with 554 (the server refuses the message).</summary>
    public bool RefuseData { get; set; }

    /// <summary>True to answer DATA with 354 and then close the connection without reading the data or answering (the client cannot know whether the message was accepted).</summary>
    public bool DropAfterData { get; set; }

    /// <summary>The messages accepted so far.</summary>
    public IReadOnlyList<ReceivedMail> Received
    {
        get
        {
            lock (_received)
            {
                return _received.ToList();
            }
        }
    }

    /// <summary>How many connections were accepted (a retry would raise it).</summary>
    public int Connections => Volatile.Read(ref _attempts);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // the loop ends with the listener
        }

        _certificate.Dispose();
    }

    /// <summary>Creates a self-signed certificate for 127.0.0.1.</summary>
    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=fake-smtp.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        return new X509Certificate2(selfSigned.Export(X509ContentType.Pfx), (string?)null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>Accepts connections until stopped.</summary>
    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }

            Interlocked.Increment(ref _attempts);
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    /// <summary>Serves one connection.</summary>
    private async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        try
        {
            Stream stream = client.GetStream();
            if (_implicitTls)
            {
                var ssl = new SslStream(stream, false);
                await ssl.AuthenticateAsServerAsync(_certificate, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
                stream = ssl;
            }

            var tls = _implicitTls;
            await WriteAsync(stream, "220 fake.test ESMTP ready").ConfigureAwait(false);
            string? from = null;
            var recipients = new List<string>();
            string? authUser = null;
            while (true)
            {
                var line = await ReadLineAsync(stream).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                var upper = line.ToUpperInvariant();
                if (upper.StartsWith("EHLO", StringComparison.Ordinal) || upper.StartsWith("HELO", StringComparison.Ordinal))
                {
                    var sb = new StringBuilder("250-fake.test\r\n");
                    if (!tls)
                    {
                        sb.Append("250-STARTTLS\r\n");
                    }

                    sb.Append("250-AUTH PLAIN LOGIN\r\n250-8BITMIME\r\n250 SIZE 20971520");
                    await WriteAsync(stream, sb.ToString()).ConfigureAwait(false);
                }
                else if (upper.StartsWith("STARTTLS", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "220 Ready to start TLS").ConfigureAwait(false);
                    var ssl = new SslStream(stream, false);
                    await ssl.AuthenticateAsServerAsync(_certificate, false, SslProtocols.Tls12 | SslProtocols.Tls13, false).ConfigureAwait(false);
                    stream = ssl;
                    tls = true;
                    from = null;
                    recipients.Clear();
                }
                else if (upper.StartsWith("AUTH PLAIN", StringComparison.Ordinal))
                {
                    var payload = line.Length > 11 ? line[11..].Trim() : null;
                    if (string.IsNullOrEmpty(payload))
                    {
                        await WriteAsync(stream, "334 ").ConfigureAwait(false);
                        payload = await ReadLineAsync(stream).ConfigureAwait(false) ?? string.Empty;
                    }

                    var parts = Encoding.UTF8.GetString(Convert.FromBase64String(payload)).Split('\0');
                    authUser = await CompleteAuthAsync(stream, parts.Length == 3 ? parts[1] : null, parts.Length == 3 ? parts[2] : null).ConfigureAwait(false);
                }
                else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "334 VXNlcm5hbWU6").ConfigureAwait(false);
                    var user = Encoding.UTF8.GetString(Convert.FromBase64String(await ReadLineAsync(stream).ConfigureAwait(false) ?? string.Empty));
                    await WriteAsync(stream, "334 UGFzc3dvcmQ6").ConfigureAwait(false);
                    var password = Encoding.UTF8.GetString(Convert.FromBase64String(await ReadLineAsync(stream).ConfigureAwait(false) ?? string.Empty));
                    authUser = await CompleteAuthAsync(stream, user, password).ConfigureAwait(false);
                }
                else if (upper.StartsWith("MAIL FROM:", StringComparison.Ordinal))
                {
                    if (authUser is null)
                    {
                        await WriteAsync(stream, "530 5.7.0 Authentication required").ConfigureAwait(false);
                        continue;
                    }

                    from = Address(line);
                    recipients.Clear();
                    await WriteAsync(stream, "250 2.1.0 OK").ConfigureAwait(false);
                }
                else if (upper.StartsWith("RCPT TO:", StringComparison.Ordinal))
                {
                    var rcpt = Address(line);
                    if (RefuseRecipient is not null && string.Equals(rcpt, RefuseRecipient, StringComparison.OrdinalIgnoreCase))
                    {
                        await WriteAsync(stream, "550 5.1.1 Mailbox unavailable").ConfigureAwait(false);
                    }
                    else
                    {
                        recipients.Add(rcpt);
                        await WriteAsync(stream, "250 2.1.5 OK").ConfigureAwait(false);
                    }
                }
                else if (upper.StartsWith("DATA", StringComparison.Ordinal))
                {
                    if (RefuseData)
                    {
                        await WriteAsync(stream, "554 5.6.0 Message refused").ConfigureAwait(false);
                        continue;
                    }

                    await WriteAsync(stream, "354 End data with <CR><LF>.<CR><LF>").ConfigureAwait(false);
                    if (DropAfterData)
                    {
                        return;
                    }

                    var data = new StringBuilder();
                    while (true)
                    {
                        var dataLine = await ReadLineAsync(stream).ConfigureAwait(false);
                        if (dataLine is null)
                        {
                            return;
                        }

                        if (dataLine == ".")
                        {
                            break;
                        }

                        data.Append(dataLine.StartsWith("..", StringComparison.Ordinal) ? dataLine[1..] : dataLine).Append("\r\n");
                    }

                    var accepted = new ReceivedMail(from ?? string.Empty, recipients.ToList(), authUser, data.ToString());
                    lock (_received)
                    {
                        _received.Add(accepted);
                    }

                    try
                    {
                        OnReceived?.Invoke(accepted);
                    }
                    catch (Exception)
                    {
                        // a failing callback never changes the SMTP conversation
                    }

                    await WriteAsync(stream, "250 2.0.0 OK queued").ConfigureAwait(false);
                }
                else if (upper.StartsWith("RSET", StringComparison.Ordinal))
                {
                    from = null;
                    recipients.Clear();
                    await WriteAsync(stream, "250 OK").ConfigureAwait(false);
                }
                else if (upper.StartsWith("NOOP", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "250 OK").ConfigureAwait(false);
                }
                else if (upper.StartsWith("QUIT", StringComparison.Ordinal))
                {
                    await WriteAsync(stream, "221 Bye").ConfigureAwait(false);
                    return;
                }
                else
                {
                    await WriteAsync(stream, "502 5.5.2 Command not recognised").ConfigureAwait(false);
                }
            }
        }
        catch (Exception)
        {
            // a client that disconnects mid-conversation, or a handshake a test makes fail on purpose
        }
    }

    /// <summary>Checks the credentials (the configured login, or any non-empty user name when <see cref="AcceptAnyLogin"/> is set) and answers 235 or 535.</summary>
    private async Task<string?> CompleteAuthAsync(Stream stream, string? user, string? password)
    {
        if (AcceptAnyLogin ? !string.IsNullOrEmpty(user) : user == User && password == Password)
        {
            await WriteAsync(stream, "235 2.7.0 Authentication successful").ConfigureAwait(false);
            return user;
        }

        await WriteAsync(stream, "535 5.7.8 Authentication credentials invalid").ConfigureAwait(false);
        return null;
    }

    /// <summary>The address inside the angle brackets of MAIL FROM or RCPT TO.</summary>
    private static string Address(string line)
    {
        var open = line.IndexOf('<');
        var close = line.IndexOf('>');
        return open >= 0 && close > open ? line[(open + 1)..close] : string.Empty;
    }

    /// <summary>Writes one reply (CRLF added).</summary>
    private static async Task WriteAsync(Stream stream, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\r\n");
        await stream.WriteAsync(bytes).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>Reads one line (without CRLF); null at end of stream.</summary>
    private static async Task<string?> ReadLineAsync(Stream stream)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var read = await stream.ReadAsync(one).ConfigureAwait(false);
            if (read == 0)
            {
                return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            }

            if (one[0] == '\n')
            {
                var text = Encoding.UTF8.GetString(bytes.ToArray());
                return text.EndsWith('\r') ? text[..^1] : text;
            }

            bytes.Add(one[0]);
        }
    }
}
