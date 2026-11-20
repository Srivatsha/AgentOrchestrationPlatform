// File: SmokeTests.cs
// The first live proof: a real, pinned Chromium is launched by the engine behind the per-session egress proxy, loads a page of the local test site by NAME (allowed.test, which only
// the test resolver knows), reads text, and is closed with its profile folder deleted. If this fails nothing else in the live suite can pass.

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Opens, reads and closes a session.</summary>
[Collection("browser-live")]
public sealed class SmokeTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public SmokeTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>A session loads a page through the proxy, reads text, and closing it removes the profile folder.</summary>
    [LiveFact]
    public async Task OpenReadClose()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/");
        var text = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#h"), false, 10_000, LoadWait.Complete));
        Assert.True(text.IsOk, text.ErrorCode);
        Assert.Equal("Test site", text.Data!["text"]!.GetValue<string>());
        Assert.True(harness.Site.RequestedHosts.Contains("allowed.test:7801"));
        Assert.True(Directory.Exists(session.ProfileDirectory));

        await harness.Service.CloseAsync(session.Handle, "explicit");
        Assert.False(Directory.Exists(session.ProfileDirectory));
        Assert.Equal(0, harness.Registry.Count);
    }
}
