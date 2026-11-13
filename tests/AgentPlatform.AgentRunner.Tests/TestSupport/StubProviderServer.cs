// File: StubProviderServer.cs
// An in-process HTTP server (Kestrel on a loopback port in 8500-8599) that stands in for a model provider's
// API in tests. It speaks no wire format itself: the test supplies a responder that reads the request the
// platform's REAL adapter sent and returns the JSON a real provider would. Every request is recorded (path,
// the provider key headers, the body) so a test can assert the exact bytes on the wire, including that the
// per-call project key was present on EVERY request and that roles were sent separately. Nothing leaves the
// machine and no real key is involved.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Collections.Concurrent;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

/// <summary>One request the stub received.</summary>
/// <param name="Path">The request path, such as /v1/messages.</param>
/// <param name="ApiKeyHeader">The x-api-key header value (Anthropic's key header), or null.</param>
/// <param name="AuthorizationHeader">The Authorization header value (OpenAI's key header), or null.</param>
/// <param name="Body">The request body text.</param>
public sealed record StubRequest(string Path, string? ApiKeyHeader, string? AuthorizationHeader, string Body);

/// <summary>A loopback HTTP server that answers provider calls from a test-supplied responder.</summary>
public sealed class StubProviderServer : IAsyncDisposable
{
    private const int FirstPort = 8500;
    private const int LastPort = 8599;

    private readonly WebApplication _app;
    private readonly ConcurrentQueue<StubRequest> _requests = new();

    private StubProviderServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    /// <summary>The loopback port the server listens on (always within 8500-8599).</summary>
    public int Port { get; }

    /// <summary>The base address the platform's provider adapter should be pointed at.</summary>
    public Uri BaseAddress => new($"http://127.0.0.1:{Port}");

    /// <summary>Every request received so far, in arrival order.</summary>
    public IReadOnlyList<StubRequest> Requests => _requests.ToArray();

    /// <summary>
    /// Starts a stub on the first free port in 8500-8599.
    /// </summary>
    /// <param name="respond">Given the 1-based request number and the request, returns the status and JSON body to answer with.</param>
    /// <returns>The running server.</returns>
    /// <exception cref="InvalidOperationException">When no port in the range is free.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Walk the range from a random start; skip a port that already accepts connections.
    /// 2. Build a Kestrel app with one catch-all POST route that records the request and answers from the responder.
    /// 3. Start it; if the bind races with another process, move to the next port.
    /// </remarks>
    public static async Task<StubProviderServer> StartAsync(Func<int, StubRequest, (int Status, string Body)> respond)
    {
        var width = LastPort - FirstPort + 1;
        var start = Random.Shared.Next(width);
        for (var i = 0; i < width; i++)
        {
            var port = FirstPort + ((start + i) % width);
            if (IsListening(port))
            {
                continue;
            }

            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            var app = builder.Build();
            StubProviderServer? server = null;
            var count = 0;
            app.MapPost("/{**path}", async (HttpContext context) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var body = await reader.ReadToEndAsync();
                var request = new StubRequest(
                    context.Request.Path.Value ?? string.Empty,
                    context.Request.Headers.TryGetValue("x-api-key", out var key) ? key.ToString() : null,
                    context.Request.Headers.TryGetValue("Authorization", out var auth) ? auth.ToString() : null,
                    body);
                server!._requests.Enqueue(request);
                if (request.Path.EndsWith("/messages", StringComparison.Ordinal) && HasUnsafeToolId(body))
                {
                    // Like the real Anthropic API: tool_use.id and tool_use_id must match ^[a-zA-Z0-9_-]+$.
                    Interlocked.Increment(ref count);
                    return Results.Content("{\"type\":\"error\",\"error\":{\"type\":\"invalid_request_error\",\"message\":\"tool_use ids must match ^[a-zA-Z0-9_-]+$\"}}", "application/json", statusCode: 400);
                }

                var (status, answer) = respond(Interlocked.Increment(ref count), request);
                return Results.Content(answer, "application/json", statusCode: status);
            });

            try
            {
                await app.StartAsync();
            }
            catch (IOException)
            {
                await app.DisposeAsync();
                continue;
            }

            server = new StubProviderServer(app, port);
            return server;
        }

        throw new InvalidOperationException("No free port in 8500-8599 for the stub provider.");
    }

    /// <summary>Whether an Anthropic request body carries a tool_use id or tool_use_id that fails ^[a-zA-Z0-9_-]+$.</summary>
    /// <param name="body">The request body text.</param>
    /// <returns>True when any such id is unsafe; false when all are safe or the body is not JSON.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the body; a non-JSON body is not this check's concern.
    /// 2. Walk every element; for a tool_use object test its id, and for any object test its tool_use_id.
    /// </remarks>
    private static bool HasUnsafeToolId(string body)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(body);
            return Walk(document.RootElement);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }

        static bool Unsafe(System.Text.Json.JsonElement value) =>
            value.ValueKind != System.Text.Json.JsonValueKind.String
            || !System.Text.RegularExpressions.Regex.IsMatch(value.GetString() ?? string.Empty, "^[a-zA-Z0-9_-]+$");

        static bool Walk(System.Text.Json.JsonElement element)
        {
            switch (element.ValueKind)
            {
                case System.Text.Json.JsonValueKind.Object:
                    if (element.TryGetProperty("tool_use_id", out var useId) && Unsafe(useId))
                    {
                        return true;
                    }

                    if (element.TryGetProperty("type", out var type) && type.ValueKind == System.Text.Json.JsonValueKind.String
                        && type.GetString() == "tool_use" && (!element.TryGetProperty("id", out var id) || Unsafe(id)))
                    {
                        return true;
                    }

                    return element.EnumerateObject().Any(p => Walk(p.Value));
                case System.Text.Json.JsonValueKind.Array:
                    return element.EnumerateArray().Any(Walk);
                default:
                    return false;
            }
        }
    }

    /// <summary>Whether something already accepts connections on a loopback port.</summary>
    /// <param name="port">The port.</param>
    /// <returns>True when a connection succeeds.</returns>
    private static bool IsListening(int port)
    {
        try
        {
            using var client = new TcpClient();
            return client.ConnectAsync("127.0.0.1", port).Wait(TimeSpan.FromMilliseconds(200)) && client.Connected;
        }
        catch (Exception ex) when (ex is SocketException or AggregateException)
        {
            return false;
        }
    }

    /// <summary>Stops the server and frees the port.</summary>
    /// <returns>A task that completes when the server has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
