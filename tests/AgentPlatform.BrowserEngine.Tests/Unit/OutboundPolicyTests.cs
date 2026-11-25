// File: OutboundPolicyTests.cs
// [UNIT] tests of the pure outbound pieces: host and URL normalisation (BE-C08), address classification (BE-C07), the per-request egress policy (BE-C05) and the navigation
// rules (BE-C12). No browser, no network.

using System.Net;
using AgentPlatform.AgentToolkit.Infrastructure.Security;
using AgentPlatform.BrowserEngine.Application.Policy;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Unit;

/// <summary>Normalisation, classification and policy decisions.</summary>
public sealed class OutboundPolicyTests
{
    private static readonly BrowserAddressClassifier Classifier = new(address => new DefaultNetworkAddressClassifier(false).IsPrivateOrReserved(address));

    /// <summary>BE-C08: IP-like hosts in any encoding are addresses, never names; look-alikes and trailing dots are normalised; garbage is invalid.</summary>
    [Theory]
    [InlineData("2130706433", HostKind.Address, "127.0.0.1")]
    [InlineData("0177.0.0.1", HostKind.Address, "127.0.0.1")]
    [InlineData("0x7f.1", HostKind.Address, "127.0.0.1")]
    [InlineData("127.1", HostKind.Address, "127.0.0.1")]
    [InlineData("0x7f000001", HostKind.Address, "127.0.0.1")]
    [InlineData("169.254.169.254", HostKind.Address, "169.254.169.254")]
    [InlineData("[::1]", HostKind.Address, "::1")]
    [InlineData("::ffff:169.254.169.254", HostKind.Address, "::ffff:169.254.169.254")]
    [InlineData("allowed.test", HostKind.Name, "allowed.test")]
    [InlineData("ALLOWED.Test.", HostKind.Name, "allowed.test")]
    [InlineData("a-b_c.example.com", HostKind.Name, "a-b_c.example.com")]
    [InlineData("999.1.1.1", HostKind.Invalid, "")]
    [InlineData("1.2.3.4.5", HostKind.Invalid, "")]
    [InlineData("", HostKind.Invalid, "")]
    [InlineData("a b.com", HostKind.Invalid, "")]
    [InlineData("user@host.com", HostKind.Invalid, "")]
    [InlineData("host/path", HostKind.Invalid, "")]
    public void HostNormalisation(string host, HostKind kind, string text)
    {
        var result = BrowserUrlNormaliser.NormaliseHost(host);
        Assert.Equal(kind, result.Kind);
        if (kind != HostKind.Invalid)
        {
            Assert.Equal(text, result.Text);
        }
    }

    /// <summary>BE-C08: a Cyrillic look-alike of an allowed host is a different, punycode host; userinfo is refused; only http and https parse.</summary>
    [Fact]
    public void UrlNormalisation()
    {
        Assert.True(BrowserUrlNormaliser.TryNormaliseUrl("https://allowed.test./path?q=1", out var url));
        Assert.Equal("allowed.test", url.Host.Text);
        Assert.Equal(443, url.Port);
        Assert.True(BrowserUrlNormaliser.TryNormaliseUrl("http://allowed.test:7801/", out var http));
        Assert.Equal(7801, http.Port);

        Assert.True(BrowserUrlNormaliser.TryNormaliseUrl("https://\u0430llowed.test/", out var lookalike));
        Assert.StartsWith("xn--", lookalike.Host.Text);
        Assert.NotEqual("allowed.test", lookalike.Host.Text);

        foreach (var refused in new[] { "https://user:pw@allowed.test/", "file:///C:/Windows/win.ini", "ftp://allowed.test/", "javascript:alert(1)", "data:text/html,x", "relative/path", "", "ws://allowed.test/" })
        {
            Assert.False(BrowserUrlNormaliser.TryNormaliseUrl(refused, out _), refused);
        }
    }

    /// <summary>BE-C07: reserved and embedded addresses are refused; ordinary public addresses are allowed.</summary>
    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::a9fe:a9fe")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("64:ff9b:1::1")]
    [InlineData("2002:a9fe:a9fe::1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    [InlineData("fd00:ec2::254")]
    [InlineData("100.100.100.200")]
    [InlineData("ff02::1")]
    [InlineData("fe80::1%3")]
    [InlineData("fec0::1")]
    [InlineData("2001:db8::1")]
    [InlineData("100::1")]
    [InlineData("192.0.0.8")]
    [InlineData("192.88.99.1")]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    public void RefusesReservedAndEmbedded(string address) => Assert.True(Classifier.IsPrivateOrReserved(IPAddress.Parse(address)), address);

    /// <summary>BE-C07 (owner decision 2026-11-20): public AND private/intranet IPv4 and IPv6 addresses (and one embedded in NAT64 or 6to4) are allowed; only the fixed protections refuse.</summary>
    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("2606:2800:220:1::")]
    [InlineData("64:ff9b::5db8:d822")]
    [InlineData("2002:5db8:d822::1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("fc00::1")]
    public void AllowsPublicAndPrivate(string address) => Assert.False(Classifier.IsPrivateOrReserved(IPAddress.Parse(address)), address);

    /// <summary>Builds an egress policy for the policy tests (no host or port lists exist: scheme, fixed protections and platform endpoints only).</summary>
    private static BrowserEgressPolicy Policy(bool plain = false, bool development = false, params string[] platformEndpoints) =>
        new(plain, development, new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(platformEndpoints));

    /// <summary>BE-C05 (reduced): scheme, any port 1-65535 (the BrowserEngine:AllowedPorts list is retired), any ordinary host (no list), metadata and loopback refusals, address literals under the fixed rules, and production refusing http.</summary>
    /// <param name="scheme">The scheme.</param>
    /// <param name="host">The host.</param>
    /// <param name="port">The port.</param>
    /// <param name="allowed">Whether the request is allowed.</param>
    /// <param name="reason">The refusal code.</param>
    [Theory]
    [InlineData("https", "app.example.com", 443, true, "")]
    [InlineData("https", "APP.example.com.", 443, true, "")]
    [InlineData("https", "any.other-host.example.org", 443, true, "")]
    [InlineData("https", "intranet-portal", 443, true, "")]
    [InlineData("https", "10.0.0.5", 443, true, "")]
    [InlineData("https", "app.example.com", 22, true, "")]
    [InlineData("https", "app.example.com", 25, true, "")]
    [InlineData("https", "app.example.com", 1433, true, "")]
    [InlineData("https", "app.example.com", 8443, true, "")]
    [InlineData("https", "app.example.com", 0, false, "PORT")]
    [InlineData("https", "app.example.com", 65536, false, "PORT")]
    [InlineData("http", "app.example.com", 443, false, "SCHEME")]
    [InlineData("ws", "app.example.com", 443, false, "SCHEME")]
    [InlineData("ftp", "app.example.com", 443, false, "SCHEME")]
    [InlineData("file", "app.example.com", 443, false, "SCHEME")]
    [InlineData("https", "127.0.0.1", 443, false, "IP_LITERAL")]
    [InlineData("https", "2130706433", 443, false, "IP_LITERAL")]
    [InlineData("https", "[::1]", 443, false, "IP_LITERAL")]
    [InlineData("https", "169.254.169.254", 443, false, "IP_LITERAL")]
    [InlineData("https", "localhost", 443, false, "HOST_NOT_ALLOWED")]
    [InlineData("https", "metadata.google.internal", 443, false, "HOST_NOT_ALLOWED")]
    [InlineData("https", "", 443, false, "HOST_INVALID")]
    [InlineData("wss", "app.example.com", 443, true, "")]
    public void EgressPolicyDecisions(string scheme, string host, int port, bool allowed, string reason)
    {
        var decision = Policy().Decide(scheme, host, port);
        Assert.Equal(allowed, decision.Allowed);
        if (!allowed)
        {
            Assert.Equal(reason, decision.Reason);
        }
    }

    /// <summary>Loopback is allowed only in Development (D3); the platform's own endpoints are refused in every environment, in every loopback spelling.</summary>
    [Fact]
    public void LoopbackOnlyInDevelopment_PlatformEndpointsAlwaysRefused()
    {
        var development = Policy(plain: true, development: true, platformEndpoints: "localhost:5000");
        Assert.True(development.Decide("http", "localhost", 7801).Allowed);
        Assert.True(development.Decide("http", "127.0.0.1", 7801).Allowed);
        Assert.Equal("PLATFORM_ENDPOINT", development.Decide("http", "localhost", 5000).Reason);
        Assert.Equal("PLATFORM_ENDPOINT", development.Decide("http", "127.0.0.1", 5000).Reason);
        Assert.False(Policy(plain: true, development: false).Decide("http", "localhost", 7801).Allowed);
        Assert.Equal("PLATFORM_ENDPOINT", Policy(platformEndpoints: "broker.corp.example:443").Decide("https", "broker.corp.example", 443).Reason);
    }

    /// <summary>SE-D05: a named platform endpoint is refused by address too: its IP literal (in any encoding the normaliser accepts) on that port is PLATFORM_ENDPOINT once the refresher published its address; another port is allowed.</summary>
    [Fact]
    public void PlatformEndpoint_IpLiteral_RefusedByResolvedAddress()
    {
        var endpoints = new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(new[] { "platform-api.corp.example:5000" });
        endpoints.UpdateResolvedAddresses(new (IPAddress, int?)[] { (IPAddress.Parse("10.20.30.40"), 5000) });
        var policy = new BrowserEgressPolicy(allowPlainHttp: true, isDevelopment: false, endpoints);

        Assert.Equal("PLATFORM_ENDPOINT", policy.Decide("https", "10.20.30.40", 5000).Reason);
        Assert.Equal("PLATFORM_ENDPOINT", policy.Decide("https", "0x0a141e28", 5000).Reason);
        Assert.True(policy.Decide("https", "10.20.30.40", 5001).Allowed);
        Assert.True(policy.IsPlatformAddress(IPAddress.Parse("10.20.30.40"), 5000));
        Assert.False(policy.IsPlatformAddress(IPAddress.Parse("10.20.30.40"), 443));
    }

    /// <summary>BE-C05: plain http and ws are allowed only when the environment says so; there is no port list (any port 1-65535).</summary>
    [Fact]
    public void PlainHttpOnlyInDevelopmentAndTest()
    {
        Assert.True(Policy(plain: true).Decide("http", "app.example.com", 80).Allowed);
        Assert.True(Policy(plain: true).Decide("ws", "app.example.com", 80).Allowed);
        Assert.True(Policy(plain: true).Decide("http", "app.example.com", 8080).Allowed);
        Assert.Equal("SCHEME", Policy(plain: false).Decide("http", "app.example.com", 80).Reason);
    }

    /// <summary>BE-C12: navigation targets are absolute http(s) URLs that pass the egress rules with no userinfo; schemes like file, data, chrome, view-source, javascript and ftp are refused.</summary>
    [Theory]
    [InlineData("https://app.example.com/page", true)]
    [InlineData("https://app.example.com:443/page?x=1#f", true)]
    [InlineData("http://app.example.com/page", false)]
    [InlineData("https://other.example.com/", true)]
    [InlineData("file:///C:/Windows/win.ini", false)]
    [InlineData("data:text/html,<p>x</p>", false)]
    [InlineData("chrome://settings", false)]
    [InlineData("chrome-extension://abc/x.html", false)]
    [InlineData("view-source:https://app.example.com/", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("ftp://app.example.com/", false)]
    [InlineData("ws://app.example.com/", false)]
    [InlineData("about:blank", false)]
    [InlineData("https://user:pw@app.example.com/", false)]
    [InlineData("//app.example.com/", false)]
    public void RefusesSchemes(string url, bool acceptable) => Assert.Equal(acceptable, BrowserNavigationRules.IsAcceptableTarget(url, Policy()));

    /// <summary>BE-C12: after a navigation the page URL must be exactly about:blank or an allowed http(s) URL.</summary>
    [Theory]
    [InlineData("about:blank", true)]
    [InlineData("https://app.example.com/x", true)]
    [InlineData("about:srcdoc", false)]
    [InlineData("data:text/html,x", false)]
    [InlineData("blob:https://app.example.com/1", false)]
    [InlineData("chrome-error://chromewebdata/", false)]
    [InlineData("https://evil.com/", true)]
    [InlineData("https://169.254.169.254/", false)]
    public void PageUrlAfterNavigation(string url, bool acceptable) => Assert.Equal(acceptable, BrowserNavigationRules.IsAcceptablePageUrl(url, Policy()));
}
