// File: ReviewCycleLiveTests.cs
// build-browser-engine review 1, against a REAL Chromium and the local test site:
//   B2  a session opened from one connection revision is closed, and its browser process ends, when the next step finds another revision active; the step is refused CONNECTION_CHANGED;
//   S6  the browser starts and works with the allow-listed environment (a canary variable in the Runner's own environment never reaches the browser's launch options).

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Revision binding and environment allow-list against a real browser.</summary>
[Collection("browser-live")]
public sealed class ReviewCycleLiveTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public ReviewCycleLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>B2: open a real session, activate a new revision, run the next step: CONNECTION_CHANGED, the session is gone from the registry and its browser process is gone.</summary>
    [LiveFact]
    public async Task NewRevisionEndsTheRealSessionAndItsBrowserProcess()
    {
        var h = new RuntimeHarness(engine: _fixture.Engine);
        try
        {
            var handle = await h.OpenAsync();
            var profile = h.Registry.All().Single().ProfileDirectory;
            var step = "{\"sessionId\":\"" + handle + "\"}";
            Assert.True((await h.Runtime.RunAsync(h.Call("get_page_url", step), CancellationToken.None)).IsOk);
            if (OperatingSystem.IsWindows())
            {
                Assert.NotEmpty(ProcessProbe.CommandLinesContaining(profile)); // control: the browser is running
            }

            h.Catalog.RevisionId = Guid.NewGuid();
            var refused = await h.Runtime.RunAsync(h.Call("get_page_url", step), CancellationToken.None);

            Assert.Equal(BrowserErrorCodes.ConnectionChanged, refused.ErrorCode);
            Assert.False(refused.Retryable);
            Assert.Equal(0, h.Registry.Count);
            Assert.Contains(h.Audit.ClosedRecords, r => r.Reason == "connectionChanged");
            if (OperatingSystem.IsWindows())
            {
                Assert.True(await ProcessProbe.WaitUntilGoneAsync(profile, TimeSpan.FromSeconds(15)), "the browser process of the changed connection is still alive");
            }

            Assert.False(Directory.Exists(profile));
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>S6: a canary variable in the Runner's environment is not in the browser's launch environment, and a browser launched with the allow-list opens a page and answers.</summary>
    [LiveFact]
    public async Task BrowserStartsWithTheAllowListedEnvironment()
    {
        Environment.SetEnvironmentVariable("BE_ENV_CANARY_SECRET", "canary-value");
        try
        {
            await using var harness = _fixture.NewHarness();

            var session = await harness.OpenAsync("/blank");

            var url = await harness.RunAsync(session, new GetPageUrlCommand());
            Assert.True(url.IsOk, url.ErrorCode);
            var options = AgentPlatform.BrowserEngine.Playwright.BrowserLaunchProfile.Build(
                new AgentPlatform.BrowserEngine.Application.Sessions.BrowserLaunchRequest("bs_env", session.ProfileDirectory, "127.0.0.1", 1, "u", "p", AgentPlatform.BrowserEngine.Application.Sessions.BrowserKind.Chromium, false, false, TestPolicy.Create(), new AgentPlatform.BrowserEngine.Application.Network.EgressObserver(), 3), false);
            Assert.DoesNotContain(options.Env!, pair => pair.Key == "BE_ENV_CANARY_SECRET");
            Assert.Equal(session.ProfileDirectory, options.Env!.Single(p => p.Key == "TEMP").Value);
        }
        finally
        {
            Environment.SetEnvironmentVariable("BE_ENV_CANARY_SECRET", null);
        }
    }
}
