// File: TestPorts.cs
// Hands out free loopback TCP ports to the test hosts and child processes this project starts. The tests used to
// hard-code ports (the Credential Broker on 8843, the Approvals test host on 18901 to 18904). Several worktrees run
// this suite on one machine at the same time, so a fixed port was sometimes already owned by a sibling run's process.
// The second listener then either failed to start or, worse, bound the other address family (::1 versus 127.0.0.1)
// so that "localhost" reached the SIBLING's host, which rejected this run's service token with 401 or answered
// for a different database ("No run exists for RunId ..."). A port chosen by the operating system removes the clash.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Net;
using System.Net.Sockets;

/// <summary>Finds free TCP ports so concurrent test runs never share a listener.</summary>
public static class TestPorts
{
    /// <summary>Returns a port that was free on the loopback interface a moment ago.</summary>
    /// <returns>The port number.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind a listener to port 0 so the operating system picks an unused port.
    /// 2. Read the port, then release the listener so the caller can bind it.
    /// </remarks>
    public static int GetFree()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
