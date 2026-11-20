// File: GraphMailboxClientTests.cs
// [HTTP] tests of the Microsoft Graph mailbox client (build-email-intake; control EI-C45; Q7) against a loopback stub server: the client calls only the one mailbox's path,
// refuses redirects, honours Retry-After up to 120 s (beyond that THROTTLED), downloads raw MIME through /$value so the same MIME pipeline applies, and is OFF unless
// EmailIntake:Graph:Enabled. NEVER TESTED AGAINST A REAL MICROSOFT 365 TENANT (residual risk R-E9).

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.AgentRunner.Infrastructure.EmailIntake;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>EI-C45.</summary>
public sealed class GraphMailboxClientTests
{
    private const string Mailbox = "ap@contoso.example";

    /// <summary>EI-C45: every Graph request goes to /users/{mailbox}/...; the token goes to the authority; the raw message comes from /$value and parses.</summary>
    [Fact]
    public async Task UsesOnlyMailboxPath_SameMimePipeline()
    {
        using var stub = new GraphStub();
        await using var client = await ConnectAsync(stub);
        await client.OpenFolderAsync("inbox", CancellationToken.None);
        var listed = Assert.Single(await client.ListNewAsync(0, 10, CancellationToken.None));
        var raw = await client.FetchRawAsync(listed, 1024 * 1024, CancellationToken.None);
        await client.MarkAsync(listed, MailboxMarkKind.Processed, null, CancellationToken.None);
        var parsed = await new AgentPlatform.EmailIntake.MailKit.MimeKitMailParser().ParseAsync(raw!, CancellationToken.None);
        Assert.Equal("Invoice 7", parsed.Mail!.Subject);
        var graphPaths = stub.Paths.Where(p => !p.Contains("/oauth2/", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(graphPaths);
        Assert.All(graphPaths, p => Assert.StartsWith("/v1.0/users/" + Uri.EscapeDataString(Mailbox) + "/", p, StringComparison.Ordinal));
    }

    /// <summary>EI-C45: a redirect is never followed.</summary>
    [Fact]
    public async Task RedirectRefused()
    {
        using var stub = new GraphStub { RedirectFolder = true };
        await using var client = await ConnectAsync(stub);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => client.OpenFolderAsync("inbox", CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.ProtocolError, ex.Code);
        Assert.DoesNotContain(stub.Paths, p => p.Contains("/elsewhere", StringComparison.Ordinal));
    }

    /// <summary>EI-C45: Retry-After above 120 s is THROTTLED at once (no long wait); a short one is honoured and retried.</summary>
    [Fact]
    public async Task RetryAfterCapped()
    {
        using var slow = new GraphStub { ThrottleSeconds = 600 };
        await using var client = await ConnectAsync(slow);
        var ex = await Assert.ThrowsAsync<MailboxException>(() => client.OpenFolderAsync("inbox", CancellationToken.None));
        Assert.Equal(MailboxErrorCodes.Throttled, ex.Code);
        using var quick = new GraphStub { ThrottleSeconds = 1 };
        await using var retried = await ConnectAsync(quick);
        await retried.OpenFolderAsync("inbox", CancellationToken.None);
    }

    /// <summary>Q7: the provider is off unless enabled.</summary>
    [Fact]
    public void DisabledByDefault()
    {
        var options = new EmailIntakeOptions();
        Assert.False(new GraphMailboxClientFactory(options, new MailboxTargetPolicy(options, "Development", _ => true)).Supports(MailboxProtocols.Graph));
    }

    private static Task<IMailboxClient> ConnectAsync(GraphStub stub)
    {
        var options = new EmailIntakeOptions();
        options.Graph.Enabled = true;
        options.Graph.BaseUrl = stub.BaseUrl + "v1.0";
        options.Graph.AuthorityUrl = stub.BaseUrl + "authority";
        options.Development.AllowLoopback = true;
        var factory = new GraphMailboxClientFactory(options, new MailboxTargetPolicy(options, "Development", _ => true));
        var credential = new MailboxCredential(new Dictionary<string, string> { ["tenantId"] = "contoso.example", ["clientId"] = "client", ["clientSecret"] = "Graph-MARKER-secret" });
        return factory.ConnectAsync(new MailboxTarget(MailboxProtocols.Graph, null, 443, null, Mailbox), credential, CancellationToken.None);
    }

    /// <summary>A minimal loopback HTTP/1.1 stub of the Graph endpoints the client uses (Connection: close per request).</summary>
    private sealed class GraphStub : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _loop;
        private int _throttled;

        public GraphStub()
        {
            _listener.Start();
            _loop = Task.Run(LoopAsync);
        }

        public string BaseUrl => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";

        public ConcurrentQueue<string> Paths { get; } = new();

        public bool RedirectFolder { get; init; }

        public int ThrottleSeconds { get; init; }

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

        private async Task LoopAsync()
        {
            try
            {
                while (true)
                {
                    var tcp = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    _ = Task.Run(() => ServeAsync(tcp));
                }
            }
            catch (Exception)
            {
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using (tcp)
            {
                var stream = tcp.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII);
                var requestLine = await reader.ReadLineAsync().ConfigureAwait(false) ?? string.Empty;
                var length = 0;
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync().ConfigureAwait(false)))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        length = int.Parse(line[15..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
                    }
                }

                if (length > 0)
                {
                    var body = new char[length];
                    await reader.ReadBlockAsync(body, 0, length).ConfigureAwait(false);
                }

                var path = requestLine.Split(' ').ElementAtOrDefault(1) ?? "/";
                Paths.Enqueue(path);
                var (status, headers, content) = Route(path);
                var bytes = Encoding.UTF8.GetBytes(content);
                var head = $"HTTP/1.1 {status}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n{headers}\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
                await stream.WriteAsync(bytes).ConfigureAwait(false);
            }
        }

        private (string Status, string Headers, string Content) Route(string path)
        {
            if (path.Contains("/oauth2/v2.0/token", StringComparison.Ordinal))
            {
                return ("200 OK", "Content-Type: application/json\r\n", "{\"access_token\":\"stub-token\",\"expires_in\":3600}");
            }

            if (ThrottleSeconds > 0 && Interlocked.Increment(ref _throttled) == 1)
            {
                return ("429 Too Many Requests", $"Retry-After: {ThrottleSeconds}\r\n", string.Empty);
            }

            if (path.Contains("/mailFolders/inbox?", StringComparison.Ordinal) && RedirectFolder)
            {
                return ("302 Found", "Location: http://127.0.0.1:1/elsewhere\r\n", string.Empty);
            }

            if (path.Contains("/mailFolders/inbox/messages", StringComparison.Ordinal))
            {
                return ("200 OK", "Content-Type: application/json\r\n", "{\"value\":[{\"id\":\"AAMk-7\",\"receivedDateTime\":\"2026-11-19T10:00:00Z\",\"categories\":[],\"singleValueExtendedProperties\":[{\"id\":\"Integer 0x0E08\",\"value\":\"200\"}]}]}");
            }

            if (path.EndsWith("/messages/AAMk-7/$value", StringComparison.Ordinal))
            {
                return ("200 OK", "Content-Type: message/rfc822\r\n", "From: ap@supplier.example\r\nSubject: Invoice 7\r\nMIME-Version: 1.0\r\nContent-Type: text/plain\r\n\r\nPay 7\r\n");
            }

            return ("200 OK", "Content-Type: application/json\r\n", "{}");
        }
    }
}
