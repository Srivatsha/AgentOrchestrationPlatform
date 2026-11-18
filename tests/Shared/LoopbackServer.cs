// File: LoopbackServer.cs
// A real HTTP listener on localhost for the connector framework's [HTTP] tests (build-connector-framework, threat model section 7: "a real loopback
// HTTP server, not a mocked handler"). It records every request (method, path and query, headers) so a test can assert what the engine actually put
// on the wire, and what a second server did NOT see. The handler writes the response. Shared by test projects through a linked Compile item.

using System.Net;
using System.Net.Sockets;

/// <summary>One request a loopback server received.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="PathAndQuery">The raw path and query as received.</param>
/// <param name="Headers">The request headers (names as received).</param>
internal sealed record SeenRequest(string Method, string PathAndQuery, IReadOnlyDictionary<string, string> Headers);

/// <summary>A loopback HTTP server with a scripted handler.</summary>
internal sealed class LoopbackServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Func<HttpListenerContext, SeenRequest, Task> _handler;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;
    private readonly List<SeenRequest> _seen = new();

    private LoopbackServer(int port, Func<HttpListenerContext, SeenRequest, Task> handler)
    {
        Port = port;
        _handler = handler;
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _loop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>The port.</summary>
    public int Port { get; }

    /// <summary>The base address, <c>http://localhost:port</c>, without a trailing slash.</summary>
    public string Origin => $"http://localhost:{Port}";

    /// <summary>A snapshot of the requests seen so far.</summary>
    public IReadOnlyList<SeenRequest> Requests
    {
        get
        {
            lock (_seen)
            {
                return _seen.ToList();
            }
        }
    }

    /// <summary>Starts a server on a free port.</summary>
    /// <param name="handler">Writes the response for one request (the response is closed afterwards).</param>
    /// <returns>The running server.</returns>
    public static LoopbackServer Start(Func<HttpListenerContext, SeenRequest, Task> handler)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            try
            {
                return new LoopbackServer(port, handler);
            }
            catch (HttpListenerException)
            {
                // The port was taken between the probe and the bind: try another.
            }
        }

        throw new InvalidOperationException("No free loopback port was found.");
    }

    /// <summary>Starts a server that answers every request with the same JSON body.</summary>
    /// <param name="json">The body.</param>
    /// <returns>The running server.</returns>
    public static LoopbackServer Json(string json) => Start((context, _) => WriteAsync(context, 200, "application/json", json));

    /// <summary>Writes a response with a text body.</summary>
    /// <param name="context">The listener context.</param>
    /// <param name="status">The status code.</param>
    /// <param name="contentType">The content type.</param>
    /// <param name="body">The body.</param>
    /// <returns>A task that completes when the body is written.</returns>
    public static async Task WriteAsync(HttpListenerContext context, int status, string contentType, string body)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested || !_listener.IsListening)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                var seen = new SeenRequest(
                    context.Request.HttpMethod, context.Request.RawUrl ?? string.Empty,
                    context.Request.Headers.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => context.Request.Headers[k] ?? string.Empty, StringComparer.OrdinalIgnoreCase));
                lock (_seen)
                {
                    _seen.Add(seen);
                }

                try
                {
                    await _handler(context, seen);
                }
                catch (Exception)
                {
                    // A client that gave up (timeout tests) breaks the pipe: nothing to report.
                }
                finally
                {
                    try
                    {
                        context.Response.Close();
                    }
                    catch (Exception)
                    {
                        // Already closed by the aborted client.
                    }
                }
            });
        }
    }

    /// <summary>Stops the listener.</summary>
    /// <returns>A task that completes when the loop has ended.</returns>
    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _listener.Close();
        try
        {
            await _loop;
        }
        catch (Exception)
        {
            // The loop ends with the listener.
        }
    }
}
