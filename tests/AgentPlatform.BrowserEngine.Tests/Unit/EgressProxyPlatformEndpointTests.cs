// File: EgressProxyPlatformEndpointTests.cs
// [UNIT, local TCP only, no browser] SE-D05: the per-session egress proxy refuses an ALIAS of a platform endpoint by RESOLVED address and port. A name the policy cannot know (alias.test)
// resolves to the address the refresher published for a named platform endpoint; the proxy answers 403 to the CONNECT, counts the refusal as PLATFORM_ENDPOINT and connects nowhere. The
// name-level policy alone would have let it through (the alias is no platform name).

using System.Net;
using System.Net.Sockets;
using System.Text;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Infrastructure.Network;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>The egress proxy's resolved-address platform endpoint check.</summary>
public sealed class EgressProxyPlatformEndpointTests
{
    /// <summary>An alias of a platform endpoint (resolving to its published address) is refused PLATFORM_ENDPOINT on that port; nothing is connected.</summary>
    [Fact]
    public async Task AliasOfPlatformEndpoint_RefusedByResolvedAddress()
    {
        var endpoints = new PlatformEndpointSet(new[] { "broker.corp.example:7811" });
        endpoints.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Loopback, 7811) });
        var resolver = new TestHostResolver();
        resolver.Overrides["alias.test"] = _ => new[] { IPAddress.Loopback };
        var observer = new EgressObserver();
        await using var proxy = new BrowserEgressProxy(new BrowserEgressPolicy(allowPlainHttp: true, isDevelopment: true, endpoints), resolver, TestClassifier.Instance, observer, NullLogger.Instance);
        proxy.Start();
        var credential = Convert.ToBase64String(Encoding.ASCII.GetBytes(proxy.Username + ":" + proxy.Password));

        var answer = await RawAsync(proxy.Port, $"CONNECT alias.test:7811 HTTP/1.1\r\nHost: alias.test:7811\r\nProxy-Authorization: Basic {credential}\r\n\r\n");

        Assert.StartsWith("HTTP/1.1 403", answer);
        Assert.Equal(1, resolver.Calls("alias.test"));
        Assert.True(observer.RefusedTotal >= 1);
        Assert.True(observer.RefusedByHost.ContainsKey("alias.test"));
    }

    /// <summary>Sends one raw request and returns what came back before the proxy closed or went quiet.</summary>
    private static async Task<string> RawAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        var buffer = new byte[4096];
        var builder = new StringBuilder();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            while (!builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                var read = await stream.ReadAsync(buffer, cancel.Token);
                if (read == 0)
                {
                    break;
                }

                builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
        }
        catch (OperationCanceledException)
        {
            // quiet: return what arrived
        }

        return builder.ToString();
    }
}
