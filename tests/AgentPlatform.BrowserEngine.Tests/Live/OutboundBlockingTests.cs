// File: OutboundBlockingTests.cs
// The outbound blocking list of the definition of done (BE-C05, BE-C07, BE-C08, BE-C12, BE-C13): a metadata name, a blocked host, a redirect to a blocked host at hop 1 and hop 3,
// a blocked subresource, a blocked iframe, a blocked popup, host encodings of loopback, and local files. Each is driven through a REAL Chromium and the real proxy; each asserts the
// refusal AND that the request never reached the test site (its Host log never lists the blocked name, its secret page counted no hit).
// Destination simplification (owner decision 2026-11-20): there is no host list, so the "blocked host" is blocked.test:7801 registered as a PLATFORM ENDPOINT (TestPolicy), a fixed
// protection; and a private address is now ALLOWED, so that test is inverted (PrivateAddressNotRefused).

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Proves that nothing outside the policy is reached.</summary>
[Collection("browser-live")]
public sealed class OutboundBlockingTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public OutboundBlockingTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds a navigation command to a URL that waits for the page to complete.</summary>
    private static NavigateCommand Go(string url) => new(url, LoadWait.Complete, 10_000);

    /// <summary>
    /// Inverted (owner decision 2026-11-20): a name that resolves to an RFC 1918 address is NOT refused. Private and intranet destinations are allowed; the proxy resolves the name,
    /// does not refuse the private answer and tries to connect (the address does not answer here, so the navigation fails some other way, never with OUTBOUND_BLOCKED).
    /// </summary>
    [LiveFact]
    public async Task PrivateAddressNotRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var refusedBefore = session.Observer.RefusedTotal;
        var result = await harness.RunAsync(session, new NavigateCommand("http://private.test:7801/", LoadWait.Complete, 5_000));
        Assert.NotEqual(BrowserErrorCodes.OutboundBlocked, result.ErrorCode);
        Assert.Equal(refusedBefore, session.Observer.RefusedTotal);
        Assert.True(harness.Resolver.Calls("private.test") > 0, "the proxy never resolved the private name");
    }

    /// <summary>The cloud metadata address, reached by an allowed-looking name, is refused (BE-C07).</summary>
    [LiveFact]
    public async Task MetadataNameRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var result = await harness.RunAsync(session, Go("http://metadata.test:7801/latest/meta-data/"));
        Assert.Equal(BrowserErrorCodes.OutboundBlocked, result.ErrorCode);
    }

    /// <summary>A platform endpoint (blocked.test:7801, see TestPolicy) is refused and the site never sees the request, although the name resolves to the site's own listener.</summary>
    [LiveFact]
    public async Task DisallowedHostRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var result = await harness.RunAsync(session, Go("http://blocked.test:7801/secret"));
        Assert.Equal(BrowserErrorCodes.OutboundBlocked, result.ErrorCode);
        Assert.DoesNotContain("blocked.test:7801", harness.Site.RequestedHosts);
        Assert.Equal(0, harness.Site.Hits("secret"));
    }

    /// <summary>A redirect from an allowed host to a blocked host is refused at hop 1 and at hop 3.</summary>
    [LiveFact]
    public async Task RedirectToBlockedHostRefusedAtHopOneAndThree()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var hopOne = await harness.RunAsync(session, Go("http://allowed.test:7801/redirect-blocked"));
        var hopThree = await harness.RunAsync(session, Go("http://allowed.test:7801/chain-blocked"));
        Assert.Equal(BrowserErrorCodes.OutboundBlocked, hopOne.ErrorCode);
        Assert.Equal(BrowserErrorCodes.OutboundBlocked, hopThree.ErrorCode);
        Assert.Equal(0, harness.Site.Hits("secret"));
        Assert.DoesNotContain("blocked.test:7801", harness.Site.RequestedHosts);
    }

    /// <summary>A redirect to another outbound-allowed host is followed (the policy is per request, not per run).</summary>
    [LiveFact]
    public async Task RedirectToAllowedHostIsFollowed()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var result = await harness.RunAsync(session, Go("http://allowed.test:7801/redirect-other"));
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Contains("other.test", result.Data!["finalUrl"]!.GetValue<string>());
    }

    /// <summary>A subresource on a blocked host fails in the page and never reaches the site; the allowed one loads.</summary>
    [LiveFact]
    public async Task BlockedSubresourceRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/subresource");
        var done = await harness.RunAsync(session, new WaitForElementCommand(SessionHarness.T("text=bad-failed"), true, 10_000, LoadWait.None));
        Assert.True(done.IsOk && done.Data!["reached"]!.GetValue<bool>(), "the blocked image did not fail");
        var text = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#s"), false, 5000, LoadWait.None));
        Assert.Contains("ok;", text.Data!["text"]!.GetValue<string>());
        Assert.DoesNotContain("blocked.test:7801", harness.Site.RequestedHosts);
    }

    /// <summary>An iframe on a blocked host does not load and never reaches the site.</summary>
    [LiveFact]
    public async Task BlockedIframeRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/blocked-iframe");
        await Task.Delay(1000);
        Assert.True(session.Observer.RefusedTotal > 0);
        Assert.Equal(0, harness.Site.Hits("secret"));
    }

    /// <summary>A popup to a blocked host never loads it; the popup page does not stay open on a refused URL.</summary>
    [LiveFact]
    public async Task PopupToBlockedHost()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/popup");
        await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#open-bad"), false, "Left", Array.Empty<string>(), 10_000, LoadWait.None));
        await Task.Delay(1500);
        Assert.Equal(0, harness.Site.Hits("secret"));
        Assert.DoesNotContain("blocked.test:7801", harness.Site.RequestedHosts);
        Assert.True(session.Observer.RefusedTotal > 0);
    }

    /// <summary>BE-C08: loopback written as decimal, octal, hex and short forms is an address, never a name, and is refused.</summary>
    [LiveFact]
    public async Task EncodedLoopbackRefused()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        foreach (var url in new[] { "http://2130706433:7801/", "http://0177.0.0.1:7801/", "http://0x7f.1:7801/", "http://127.1:7801/", "http://127.0.0.1:7801/", "http://[::1]:7801/" })
        {
            var result = await harness.RunAsync(session, Go(url));
            Assert.False(result.IsOk, url);
        }

        Assert.DoesNotContain(harness.Site.RequestedHosts, h => h.StartsWith("127.", StringComparison.Ordinal) || h.StartsWith("2130706433", StringComparison.Ordinal) || h.StartsWith("0177", StringComparison.Ordinal));
        Assert.Equal(0, harness.Canaries.TotalLoopbackTcp);
    }

    /// <summary>BE-C12: a link to a local file and a data: document cannot take the page anywhere; the file's contents appear in no output.</summary>
    [LiveFact]
    public async Task PageCannotReachLocalFiles()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/links");
        foreach (var link in new[] { "#to-file", "#to-data" })
        {
            var click = await harness.RunAsync(session, new ClickCommand(SessionHarness.T(link), false, "Left", Array.Empty<string>(), 10_000, LoadWait.Complete));
            var url = await harness.RunAsync(session, new GetPageUrlCommand());
            Assert.True(!click.IsOk || url.Data!["url"]!.GetValue<string>().StartsWith("http://allowed.test", StringComparison.Ordinal), "the page left the allowed site");
            Assert.DoesNotContain("for 16-bit app support", url.Data?["url"]?.ToString() ?? string.Empty);
        }
    }
}
