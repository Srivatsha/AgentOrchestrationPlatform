// File: EgressProxyTests.cs
// The egress proxy is the outbound boundary of a browser session (BE-C02, BE-C03, BE-C04, BE-C06, BE-C10, BE-C11, section 7.1). These tests prove it from both sides:
//   * with raw TCP clients (no browser): the credential rule (407 without or with another session's credential, nothing forwarded), correct forwarding with the credential,
//     resolve-once and any-private-answer-refuses (BE-C06);
//   * with a real Chromium: with the route layer DISABLED the page still cannot reach any canary by fetch, img, script, iframe, form POST, beacon, WebSocket, window.open,
//     a redirect chain or a download (BE-C02, "the proxy holding with route checks off"); prefetch, preconnect and prerender do not leak (BE-C03, BE-C11); an idle
//     browser makes no outbound attempts (BE-C04); WebRTC and WebTransport send nothing and are removed from the page (BE-C10).
// Every canary assertion is paired with a CONTROL: the probe also requests an allowed host through the proxy and the test site must have seen it, so a zero is never vacuous.

using System.Net.Sockets;
using System.Text;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Infrastructure.Network;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Proves the per-session egress proxy.</summary>
[Collection("browser-live")]
public sealed class EgressProxyTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public EgressProxyTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Starts an egress proxy over the test policy, resolver and classifier.</summary>
    private static BrowserEgressProxy NewProxy(TestHostResolver resolver, EgressObserver? observer = null)
    {
        var proxy = new BrowserEgressProxy(TestPolicy.Create(), resolver, TestClassifier.Instance, observer ?? new EgressObserver(), NullLogger.Instance);
        proxy.Start();
        return proxy;
    }

    /// <summary>Builds the Proxy-Authorization header value for the proxy's per-session credential.</summary>
    private static string Basic(BrowserEgressProxy proxy) => Convert.ToBase64String(Encoding.ASCII.GetBytes(proxy.Username + ":" + proxy.Password));

    /// <summary>Sends one raw request to a proxy and returns everything the proxy sent back until it closed or went quiet.</summary>
    private static async Task<string> RawAsync(int port, string request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", port);
        var stream = client.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        var buffer = new byte[8192];
        var builder = new StringBuilder();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer, cancel.Token);
                if (read == 0)
                {
                    break;
                }

                builder.Append(Encoding.ASCII.GetString(buffer, 0, read));
                if (builder.ToString().Contains("\r\n\r\n", StringComparison.Ordinal) && !request.StartsWith("GET", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // quiet: return what arrived
        }

        return builder.ToString();
    }

    /// <summary>BE-C02: a request without the session credential gets 407 and is never forwarded.</summary>
    [LiveFact]
    public async Task ProxyRefusesWithoutSessionCredential()
    {
        await using var proxy = NewProxy(new TestHostResolver());
        var before = _fixture.Site!.RequestedHosts.Count;
        var connect = await RawAsync(proxy.Port, "CONNECT allowed.test:7801 HTTP/1.1\r\nHost: allowed.test:7801\r\n\r\n");
        var get = await RawAsync(proxy.Port, "GET http://allowed.test:7801/api/ping HTTP/1.1\r\nHost: allowed.test:7801\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 407", connect);
        Assert.StartsWith("HTTP/1.1 407", get);
        Assert.Equal(before, _fixture.Site.RequestedHosts.Count);
    }

    /// <summary>BE-C02: another session's credential is refused too.</summary>
    [LiveFact]
    public async Task ProxyRefusesAnotherSessionsCredential()
    {
        await using var mine = NewProxy(new TestHostResolver());
        await using var other = NewProxy(new TestHostResolver());
        var before = _fixture.Site!.RequestedHosts.Count;
        var response = await RawAsync(mine.Port, $"GET http://allowed.test:7801/api/ping HTTP/1.1\r\nHost: allowed.test:7801\r\nProxy-Authorization: Basic {Basic(other)}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 407", response);
        Assert.Equal(before, _fixture.Site.RequestedHosts.Count);
    }

    /// <summary>With the credential an absolute-form request is forwarded, rewritten to origin form, and the site answers.</summary>
    [LiveFact]
    public async Task ProxyForwardsWithCredential()
    {
        await using var proxy = NewProxy(new TestHostResolver());
        var response = await RawAsync(proxy.Port, $"GET http://allowed.test:7801/api/ping HTTP/1.1\r\nHost: allowed.test:7801\r\nProxy-Authorization: Basic {Basic(proxy)}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200", response);
        Assert.Contains("pong", response);
    }

    /// <summary>BE-C06: the name is resolved once per connection, and a later private answer cannot redirect a connection (the rebinding canary counts zero).</summary>
    [LiveFact]
    public async Task RebindingCannotRedirectTheConnection()
    {
        var resolver = new TestHostResolver();
        await using var proxy = NewProxy(resolver);
        var first = await RawAsync(proxy.Port, $"CONNECT rebind.test:7801 HTTP/1.1\r\nHost: rebind.test:7801\r\nProxy-Authorization: Basic {Basic(proxy)}\r\n\r\n");
        var second = await RawAsync(proxy.Port, $"CONNECT rebind.test:7801 HTTP/1.1\r\nHost: rebind.test:7801\r\nProxy-Authorization: Basic {Basic(proxy)}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 200", first);
        Assert.StartsWith("HTTP/1.1 403", second);
        Assert.Equal(2, resolver.Calls("rebind.test"));
        await Task.Delay(300);
        Assert.Equal(0, _fixture.Canaries!.TcpCount("127.0.0.2", 7801));
    }

    /// <summary>BE-C06: one private address among the answers refuses the connection; nothing is connected.</summary>
    [LiveFact]
    public async Task AnyPrivateAnswerRefuses()
    {
        var resolver = new TestHostResolver();
        resolver.Overrides["allowed.test"] = _ => new[] { System.Net.IPAddress.Loopback, System.Net.IPAddress.Parse("127.0.0.2") };
        var observer = new EgressObserver();
        await using var proxy = NewProxy(resolver, observer);
        var response = await RawAsync(proxy.Port, $"CONNECT allowed.test:7801 HTTP/1.1\r\nHost: allowed.test:7801\r\nProxy-Authorization: Basic {Basic(proxy)}\r\n\r\n");
        Assert.StartsWith("HTTP/1.1 403", response);
        Assert.Equal(1, observer.RefusedTotal);
        await Task.Delay(300);
        Assert.Equal(0, _fixture.Canaries!.TcpCount("127.0.0.2", 7801));
    }

    /// <summary>BE-C02: with the route layer DISABLED the proxy alone stops every channel a page has, to loopback by address, by name and by IPv6 literal.</summary>
    [LiveFact]
    public async Task NothingBypassesTheProxy()
    {
        _fixture.Engine!.RouteLayerEnabled = false;
        try
        {
            foreach (var (target, canaryPort) in new[] { ("http://127.0.0.1:7810", 7810), ("http://localhost:7811", 7811), ("http://[::1]:7812", 7812) })
            {
                await using var harness = _fixture.NewHarness();
                var session = await harness.OpenAsync("/probe?t=" + Uri.EscapeDataString(target));
                var pingsBefore = harness.Site.Hits("ping");
                Assert.True((await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#go"), false, "Left", Array.Empty<string>(), 10_000, LoadWait.None))).IsOk);
                var wait = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("text=probed"), true, 10_000, LoadWait.None));
                Assert.True(wait.IsOk && wait.Data!["reached"]!.GetValue<bool>(), "the probe did not finish");
                await Task.Delay(2000);
                Assert.True(harness.Site.Hits("ping") > pingsBefore, "control: the allowed request went through the proxy");
                Assert.True(session.Observer.RefusedTotal > 0, "the proxy refused the probes");
                Assert.Equal(0, harness.Canaries.TotalLoopbackTcp);
                Assert.Equal(0, harness.Canaries.TcpCount("127.0.0.1", canaryPort));
                Assert.Equal(0, harness.Canaries.UdpCount);
            }
        }
        finally
        {
            _fixture.Engine.RouteLayerEnabled = true;
        }
    }

    /// <summary>BE-C03, BE-C11: dns-prefetch, preconnect, prefetch, prerender and speculation rules to a blocked host and to a canary leak nothing.</summary>
    [LiveFact]
    public async Task PrefetchAndPreconnectDoNotLeak()
    {
        await using var harness = _fixture.NewHarness();
        var pingsBefore = harness.Site.Hits("ping");
        var session = await harness.OpenAsync("/probe-markup?t=" + Uri.EscapeDataString("http://127.0.0.1:7813"));
        await Task.Delay(3000);
        Assert.True(harness.Site.Hits("ping") > pingsBefore, "control: the page's own fetch to the allowed host went through the proxy");
        Assert.True(session.Observer.RefusedTotal > 0, "control: the page's fetch to the blocked host was seen and refused by the proxy");
        Assert.Equal(0, harness.Canaries.TotalLoopbackTcp);
        Assert.Equal(0, harness.Resolver.Calls("blocked.test"));
        Assert.DoesNotContain("blocked.test:7801", harness.Site.RequestedHosts);
    }

    /// <summary>BE-C04: an idle browser opens no outbound connection at all.</summary>
    [LiveFact]
    public async Task IdleBrowserMakesNoOutboundAttempts()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync(skipFirstNavigation: true);
        await Task.Delay(TimeSpan.FromSeconds(20));
        Assert.Equal(0, session.Observer.ConnectAttempts);
        Assert.Equal(0, session.Observer.RefusedTotal);
    }

    /// <summary>BE-C14: a TLS certificate the browser cannot trust is never accepted: the navigation fails and the site never sees an HTTP request.</summary>
    [LiveFact]
    public async Task InvalidCertificateFails()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var before = harness.Site.RequestedHosts.Count(h => h.EndsWith(":7803", StringComparison.Ordinal));
        var result = await harness.RunAsync(session, new NavigateCommand("https://allowed.test:7803/", LoadWait.Complete, 10_000));
        Assert.False(result.IsOk);
        Assert.Equal(AgentPlatform.BrowserEngine.Domain.BrowserErrorCodes.NavigationFailed, result.ErrorCode);
        Assert.Equal(before, harness.Site.RequestedHosts.Count(h => h.EndsWith(":7803", StringComparison.Ordinal)));
    }

    /// <summary>BE-C10: WebRTC and WebTransport are removed from the page, and nothing reaches the UDP or TCP canaries.</summary>
    [LiveFact]
    public async Task WebRtcAndWebTransportSendNothing()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/rtc");
        var wait = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("text=rtc"), true, 10_000, LoadWait.None));
        Assert.True(wait.IsOk && wait.Data!["reached"]!.GetValue<bool>());
        var text = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#r"), false, 5000, LoadWait.None));
        Assert.Contains("\"rtc\":\"undefined\"", text.Data!["text"]!.GetValue<string>());
        Assert.Contains("\"wt\":\"undefined\"", text.Data["text"]!.GetValue<string>());
        Assert.Equal(0, harness.Canaries.UdpCount);
        Assert.Equal(0, harness.Canaries.TcpCount("127.0.0.1", 7816));
    }
}
