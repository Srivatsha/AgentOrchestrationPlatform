// File: BrowserEgressProxy.cs
// The per-session egress proxy: THE outbound decision point of a browser session (BE-C02, BE-C05, BE-C06, section 7.1). One listener per session on 127.0.0.1 and a random
// port, with a per-session random credential. The browser is launched so it can reach NOTHING else (proxy with the loopback bypass removed, and every name unresolvable),
// so every page, frame, script, XHR, redirect hop, WebSocket, popup and download arrives here as either
//   * CONNECT host:port (HTTPS and WebSocket), or
//   * an absolute-form request "GET http://host[:port]/path" (plain http; allowed only in Development and Test by the policy).
// For every one the proxy:
//   1. requires the session's Basic proxy credential (anything else gets 407 and is never forwarded; BE-C02);
//   2. applies the egress policy (scheme, port, host on both lists, IP literals never; BE-C05) and refuses with a fixed reason;
//   3. resolves the host name ONCE through IBrowserHostResolver, refuses if ANY answer is private or reserved (BE-C06, BE-C07), and connects ONLY to a validated address:
//      there is no second lookup, so there is no rebinding window (T1);
//   4. relays bytes. It never terminates TLS and never reads a body. For plain http it rewrites the request line to origin form, drops the proxy headers and forces
//      "Connection: close", so each request needs a fresh, freshly checked proxy connection.
// A refused CONNECT is answered 403 (the browser reports a tunnel failure); a refused absolute-form request is answered by closing the connection with no response, so a
// page can never render a body the proxy made up. Refusals are counted and coalesced per host in the EgressObserver and never logged here with a path or query (BE-C26).

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Network;

/// <summary>The egress proxy of one browser session.</summary>
public sealed class BrowserEgressProxy : IAsyncDisposable
{
    private const int MaxHeadBytes = 16 * 1024;
    private static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly BrowserEgressPolicy _policy;
    private readonly IBrowserHostResolver _resolver;
    private readonly BrowserAddressClassifier _classifier;
    private readonly EgressObserver _observer;
    private readonly ILogger _logger;
    private readonly byte[] _expectedAuthorization;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = new();
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <summary>Creates the proxy (not yet listening).</summary>
    /// <param name="policy">The session's egress policy.</param>
    /// <param name="resolver">Resolves host names (the only name resolution a session has).</param>
    /// <param name="classifier">Judges every resolved address.</param>
    /// <param name="observer">Receives attempts, refusals and byte counts.</param>
    /// <param name="logger">Logger (codes only).</param>
    public BrowserEgressProxy(BrowserEgressPolicy policy, IBrowserHostResolver resolver, BrowserAddressClassifier classifier, EgressObserver observer, ILogger logger)
    {
        _policy = policy;
        _resolver = resolver;
        _classifier = classifier;
        _observer = observer;
        _logger = logger;
        Username = "s" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        Password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _expectedAuthorization = Encoding.ASCII.GetBytes("Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes(Username + ":" + Password)));
    }

    /// <summary>The per-session proxy user name.</summary>
    public string Username { get; }

    /// <summary>The per-session random proxy credential (32 random bytes, base64url).</summary>
    public string Password { get; }

    /// <summary>The loopback port the proxy listens on (valid after <see cref="Start"/>).</summary>
    public int Port { get; private set; }

    /// <summary>Starts listening on 127.0.0.1 and a random port (BE-C02: loopback only, one listener per session).</summary>
    public void Start()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(64);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>Stops the listener and every open relay.</summary>
    /// <returns>A task that completes when the proxy has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // the loop ends on its own once the listener is stopped
            }
        }

        Task[] open;
        lock (_connections)
        {
            open = _connections.ToArray();
        }

        try
        {
            await Task.WhenAll(open).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // relays are cancelled through the stop token
        }

        _stop.Dispose();
    }

    /// <summary>Accepts connections until stopped; each is handled on its own task.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Accept a loopback connection until the proxy is stopped.
    /// 2. Hand each connection to its own task and remember the task so a stop can wait for it.
    /// </remarks>
    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            var task = HandleAsync(client);
            lock (_connections)
            {
                _connections.RemoveAll(t => t.IsCompleted);
                _connections.Add(task);
            }
        }
    }

    /// <summary>Handles one proxy connection: head, credential, policy, resolve once, validate all, connect, relay.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read the request head; require the session credential (anything else is 407 and nothing is forwarded).
    /// 2. Parse a CONNECT target or an absolute-form http request (anything else is 400); count the attempt.
    /// 3. Apply the egress policy (scheme, port, the fixed protections and the platform's own endpoints; there is no list); a refusal is counted and answered.
    /// 4. Resolve the name ONCE; no answer, any private or reserved answer, or any answer that is a platform endpoint's address on that port (SE-D05), is a refusal.
    /// 5. Connect only to a validated address; on CONNECT answer 200, else forward the origin-form head.
    /// 6. Relay bytes both ways until one side closes or the proxy stops.
    /// </remarks>
    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var head = await ReadHeadAsync(stream).ConfigureAwait(false);
                if (head is null)
                {
                    return;
                }

                if (!HasValidCredential(head))
                {
                    await WriteAsync(stream, "HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"browser\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    return;
                }

                var request = ParsedRequest.TryParse(head);
                if (request is null)
                {
                    await WriteAsync(stream, "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                    return;
                }

                _observer.RecordAttempt();
                var decision = _policy.Decide(request.Scheme, request.Host, request.Port);
                if (!decision.Allowed)
                {
                    await RefuseAsync(stream, request, decision.Host, decision.Reason!).ConfigureAwait(false);
                    return;
                }

                var addresses = await _resolver.ResolveAsync(decision.Host, _stop.Token).ConfigureAwait(false);
                if (addresses.Count == 0)
                {
                    await RefuseAsync(stream, request, decision.Host, "DNS").ConfigureAwait(false);
                    return;
                }

                if (addresses.Any(_classifier.IsPrivateOrReserved))
                {
                    await RefuseAsync(stream, request, decision.Host, "PRIVATE_ADDRESS").ConfigureAwait(false);
                    return;
                }

                // SE-D05: an alias of a platform server resolves to its address; refuse by resolved address and port.
                if (addresses.Any(address => _policy.IsPlatformAddress(address, request.Port)))
                {
                    await RefuseAsync(stream, request, decision.Host, "PLATFORM_ENDPOINT").ConfigureAwait(false);
                    return;
                }

                using var upstream = await ConnectAsync(addresses, request.Port).ConfigureAwait(false);
                if (upstream is null)
                {
                    await RefuseAsync(stream, request, decision.Host, "CONNECT").ConfigureAwait(false);
                    return;
                }

                var upstreamStream = upstream.GetStream();
                if (request.IsConnect)
                {
                    await WriteAsync(stream, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);
                }
                else
                {
                    var forwarded = request.BuildForwardedHead();
                    await upstreamStream.WriteAsync(forwarded, _stop.Token).ConfigureAwait(false);
                }

                if (request.Leftover.Length > 0)
                {
                    await upstreamStream.WriteAsync(request.Leftover, _stop.Token).ConfigureAwait(false);
                }

                await RelayAsync(stream, upstreamStream).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                _logger.LogDebug("Browser egress proxy connection ended ({FailureType}).", ex.GetType().Name);
            }
        }
    }

    /// <summary>Records and answers a refusal: 403 for CONNECT, a silent close for an absolute-form request.</summary>
    private async Task RefuseAsync(NetworkStream stream, ParsedRequest request, string host, string reason)
    {
        _observer.RecordRefusal(host, reason);
        if (request.IsConnect)
        {
            await WriteAsync(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
        }
    }

    /// <summary>Connects to the first reachable validated address with a total timeout.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Prefer IPv4 addresses and try each validated address in turn.
    /// 2. Give the whole connect phase one deadline; return null when none connects.
    /// </remarks>
    private async Task<TcpClient?> ConnectAsync(IReadOnlyList<IPAddress> addresses, int port)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(ConnectTimeout);
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var client = new TcpClient(address.AddressFamily) { NoDelay = true };
            try
            {
                await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
                return client;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or IOException)
            {
                client.Dispose();
            }
        }

        return null;
    }

    /// <summary>Copies bytes both ways until either side closes or the proxy stops.</summary>
    private async Task RelayAsync(NetworkStream client, NetworkStream upstream)
    {
        var up = CopyAsync(client, upstream);
        var down = CopyAsync(upstream, client);
        await Task.WhenAny(up, down).ConfigureAwait(false);
    }

    /// <summary>Copies one direction, counting bytes.</summary>
    private async Task CopyAsync(NetworkStream from, NetworkStream to)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var read = await from.ReadAsync(buffer, _stop.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                _observer.AddBytes(read);
                if (_observer.BudgetExceeded)
                {
                    return; // BE-C44: the session passed its byte budget; the tunnel closes and the session is ended with BROWSER_RESOURCE_LIMIT
                }

                await to.WriteAsync(buffer.AsMemory(0, read), _stop.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // one side closed
        }
    }

    /// <summary>Reads the request head (up to the blank line), keeping any bytes read beyond it.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Read into a 16 KiB buffer under a 15 s deadline.
    /// 2. Stop when the blank line ends the head; return the bytes read (the head and any body prefix), or null on EOF, timeout or an oversized head.
    /// </remarks>
    private async Task<byte[]?> ReadHeadAsync(NetworkStream stream)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(HeadTimeout);
        var buffer = new byte[MaxHeadBytes];
        var total = 0;
        try
        {
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), timeout.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    return null;
                }

                total += read;
                if (IndexOfHeadEnd(buffer, total) >= 0)
                {
                    return buffer[..total];
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException)
        {
            return null;
        }

        return null;
    }

    /// <summary>Finds the end of the head (CRLF CRLF).</summary>
    private static int IndexOfHeadEnd(byte[] buffer, int length)
    {
        for (var i = 3; i < length; i++)
        {
            if (buffer[i] == '\n' && buffer[i - 1] == '\r' && buffer[i - 2] == '\n' && buffer[i - 3] == '\r')
            {
                return i + 1;
            }
        }

        return -1;
    }

    /// <summary>Checks the Proxy-Authorization header against the session credential in constant time.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Find the Proxy-Authorization header line.
    /// 2. Compare its value with the expected Basic credential of this session in constant time.
    /// </remarks>
    private bool HasValidCredential(byte[] head)
    {
        var text = Encoding.ASCII.GetString(head, 0, Math.Max(0, IndexOfHeadEnd(head, head.Length)));
        foreach (var line in text.Split("\r\n"))
        {
            if (line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase))
            {
                var presented = Encoding.ASCII.GetBytes(line["Proxy-Authorization:".Length..].Trim());
                return presented.Length == _expectedAuthorization.Length && CryptographicOperations.FixedTimeEquals(presented, _expectedAuthorization);
            }
        }

        return false;
    }

    /// <summary>Writes a fixed ASCII text.</summary>
    private async Task WriteAsync(NetworkStream stream, string text) => await stream.WriteAsync(Encoding.ASCII.GetBytes(text), _stop.Token).ConfigureAwait(false);

    /// <summary>One parsed proxy request: a CONNECT target or an absolute-form http request.</summary>
    private sealed class ParsedRequest
    {
        private readonly string _method;
        private readonly string _pathAndQuery;
        private readonly List<string> _headers;

        /// <summary>Creates the parsed request from its already validated parts; only TryParse calls it, so an instance always holds a checked method, scheme, host, port and path.</summary>
        private ParsedRequest(string method, string scheme, string host, int port, string pathAndQuery, List<string> headers, byte[] leftover)
        {
            _method = method;
            Scheme = scheme;
            Host = host;
            Port = port;
            _pathAndQuery = pathAndQuery;
            _headers = headers;
            Leftover = leftover;
        }

        /// <summary>The scheme used for the policy decision: https for CONNECT, http for absolute-form.</summary>
        public string Scheme { get; }

        /// <summary>The target host exactly as named.</summary>
        public string Host { get; }

        /// <summary>The target port.</summary>
        public int Port { get; }

        /// <summary>Bytes the client sent after the head.</summary>
        public byte[] Leftover { get; }

        /// <summary>True for a CONNECT tunnel.</summary>
        public bool IsConnect => _method == "CONNECT";

        /// <summary>Parses a head; null when it is not a CONNECT or an absolute-form http request.</summary>
        /// <param name="head">The head bytes (and possibly a body prefix).</param>
        /// <returns>The parsed request, or null.</returns>
        /// <remarks>
        /// Steps:
        /// 1. Split the head into lines; the first must be METHOD SP target SP HTTP/1.x.
        /// 2. CONNECT: split the authority into host and port.
        /// 3. Anything else must be an absolute http URL with no userinfo; keep its host, port and path.
        /// </remarks>
        public static ParsedRequest? TryParse(byte[] head)
        {
            var end = IndexOfHeadEnd(head, head.Length);
            if (end < 0)
            {
                return null;
            }

            var lines = Encoding.ASCII.GetString(head, 0, end).Split("\r\n", StringSplitOptions.None).Where(l => l.Length > 0).ToList();
            if (lines.Count == 0)
            {
                return null;
            }

            var parts = lines[0].Split(' ');
            if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal))
            {
                return null;
            }

            var headers = lines.Skip(1).ToList();
            var leftover = head[end..];
            if (parts[0] == "CONNECT")
            {
                return TrySplitAuthority(parts[1], out var host, out var port)
                    ? new ParsedRequest("CONNECT", "https", host, port, string.Empty, headers, leftover)
                    : null;
            }

            if (!Uri.TryCreate(parts[1], UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || !string.IsNullOrEmpty(uri.UserInfo))
            {
                return null;
            }

            return new ParsedRequest(parts[0], "http", uri.IdnHost, uri.Port, uri.PathAndQuery, headers, leftover);
        }

        /// <summary>Builds the origin-form request head to send upstream: no proxy headers, Connection: close.</summary>
        /// <returns>The head bytes.</returns>
        /// <remarks>
        /// Steps:
        /// 1. Write the request line in origin form.
        /// 2. Copy the headers except the proxy and connection headers.
        /// 3. Add Host when missing and force Connection: close, so each request needs its own checked proxy connection.
        /// </remarks>
        public byte[] BuildForwardedHead()
        {
            var builder = new StringBuilder();
            builder.Append(_method).Append(' ').Append(_pathAndQuery).Append(" HTTP/1.1\r\n");
            var hasHost = false;
            foreach (var header in _headers)
            {
                var name = header.Split(':', 2)[0].Trim();
                if (name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Connection", StringComparison.OrdinalIgnoreCase) || name.Equals("Keep-Alive", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                hasHost |= name.Equals("Host", StringComparison.OrdinalIgnoreCase);
                builder.Append(header).Append("\r\n");
            }

            if (!hasHost)
            {
                builder.Append("Host: ").Append(Host).Append(Port == 80 ? string.Empty : ":" + Port).Append("\r\n");
            }

            builder.Append("Connection: close\r\n\r\n");
            return Encoding.ASCII.GetBytes(builder.ToString());
        }

        /// <summary>Splits "host:port" or "[v6]:port".</summary>
        private static bool TrySplitAuthority(string authority, out string host, out int port)
        {
            host = string.Empty;
            port = 0;
            var colon = authority.LastIndexOf(':');
            if (colon <= 0 || colon == authority.Length - 1 || !int.TryParse(authority.AsSpan(colon + 1), out port) || port is < 1 or > 65535)
            {
                return false;
            }

            host = authority[..colon];
            return host.Length > 0;
        }
    }
}
