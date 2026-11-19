// File: CanaryListeners.cs
// The canaries of the outbound tests (threat model "Test website"): TCP listeners on 127.0.0.1 ports 7810 to 7819, one UDP listener on 7815, and one TCP listener on
// 127.0.0.2:7801 (the rebinding canary: a name that the test resolver re-points at 127.0.0.2). Every outbound test asserts that the canary it is about counted ZERO
// connections or datagrams, which is how the tests prove a refused request never reached the network. A listener only counts and closes; it never answers.

using System.Net;
using System.Net.Sockets;

namespace AgentPlatform.BrowserEngine.Tests.Site;

/// <summary>Counts connections and datagrams that arrive where nothing should arrive.</summary>
public sealed class CanaryListeners : IDisposable
{
    private readonly List<TcpListener> _listeners = new();
    private readonly Dictionary<string, int> _tcp = new();
    private readonly object _gate = new();
    private readonly UdpClient _udp;
    private readonly CancellationTokenSource _stop = new();
    private int _udpCount;

    /// <summary>Starts the canaries.</summary>
    public CanaryListeners()
    {
        foreach (var port in Enumerable.Range(7810, 10))
        {
            Listen(IPAddress.Loopback, port);
        }

        Listen(IPAddress.Parse("127.0.0.2"), 7801);
        _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 7815));
        _ = Task.Run(async () =>
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await _udp.ReceiveAsync(_stop.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref _udpCount);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // stopped
            }
        });
    }

    /// <summary>The datagrams the UDP canary on 7815 received.</summary>
    public int UdpCount => Volatile.Read(ref _udpCount);

    /// <summary>The connections a TCP canary received.</summary>
    /// <param name="address">The canary's address.</param>
    /// <param name="port">The canary's port.</param>
    /// <returns>The count.</returns>
    public int TcpCount(string address, int port)
    {
        lock (_gate)
        {
            return _tcp.GetValueOrDefault(address + ":" + port);
        }
    }

    /// <summary>The connections every TCP canary on 127.0.0.1 7810 to 7819 received, summed.</summary>
    public int TotalLoopbackTcp
    {
        get
        {
            lock (_gate)
            {
                return _tcp.Where(p => p.Key.StartsWith("127.0.0.1:78", StringComparison.Ordinal)).Sum(p => p.Value);
            }
        }
    }

    /// <summary>Stops every canary.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        foreach (var listener in _listeners)
        {
            listener.Stop();
        }

        _udp.Dispose();
        _stop.Dispose();
    }

    /// <summary>Starts a canary listener on one loopback address and port.</summary>
    private void Listen(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        _listeners.Add(listener);
        var key = address + ":" + port;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _tcp[key] = _tcp.GetValueOrDefault(key) + 1;
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // stopped
            }
        });
    }
}
