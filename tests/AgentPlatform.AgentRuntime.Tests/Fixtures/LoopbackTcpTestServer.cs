// File: LoopbackTcpTestServer.cs
// The real, standalone TCP listener this chunk's tests stand up to give TcpLoopbackSessionProvider
// something genuine to connect to and disconnect from - per the dispatch brief's explicit
// instruction ("a local TCP listener you also stand up for the test"). This is test
// infrastructure only, never shipped in src/ - the production code (TcpLoopbackSessionProvider)
// connects to whatever real Host/Port a caller supplies; this class exists purely so a test has
// a real "server-tcp" target to connect to without depending on any actual external system.

namespace AgentPlatform.AgentRuntime.Tests.Fixtures;

using System.Net;
using System.Net.Sockets;
using System.Text;

/// <summary>A real, minimal line-echo TCP server: replies "ECHO: {line}" to every line received.</summary>
public sealed class LoopbackTcpTestServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    /// <summary>The real, OS-assigned port this server is listening on.</summary>
    public int Port { get; }

    /// <summary>Starts a real TCP listener on an OS-assigned loopback port.</summary>
    public LoopbackTcpTestServer()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    /// <summary>Accepts connections in a loop, handling each on its own task, until cancelled.</summary>
    /// <param name="ct">Signaled when the server is disposed.</param>
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Expected if the listener is disposed mid-accept.
        }
    }

    /// <summary>
    /// Reads newline-terminated lines from one connected client and echoes each back prefixed
    /// with "ECHO: " - just enough real protocol behavior to prove a command genuinely round-trips
    /// over the real socket TcpLoopbackSessionProvider/TcpSessionHandle established.
    /// </summary>
    /// <param name="client">The accepted client connection.</param>
    /// <param name="ct">Signaled when the server is disposed.</param>
    private static async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        var stream = client.GetStream();
        var buffer = new List<byte>();
        var singleByte = new byte[1];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(singleByte, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    return;
                }

                if (singleByte[0] == (byte)'\n')
                {
                    var line = Encoding.UTF8.GetString(buffer.ToArray());
                    buffer.Clear();
                    var replyBytes = Encoding.UTF8.GetBytes($"ECHO: {line}\n");
                    await stream.WriteAsync(replyBytes, ct).ConfigureAwait(false);
                    continue;
                }

                buffer.Add(singleByte[0]);
            }
        }
        catch (IOException)
        {
            // Expected if the client disconnects abruptly.
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }
    }

    /// <summary>Stops the listener and waits for the accept loop to finish.</summary>
    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop.ConfigureAwait(false);
        }
        catch
        {
            // Best-effort shutdown - the accept loop's own exception handling already covers
            // the expected cases.
        }

        _cts.Dispose();
    }
}
