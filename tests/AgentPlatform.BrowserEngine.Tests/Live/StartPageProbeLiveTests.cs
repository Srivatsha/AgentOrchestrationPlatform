// File: StartPageProbeLiveTests.cs
// The live proof of the start-page probe (build-browser-connection-wizard A2): a real, pinned Chromium opens a page of the local test site by NAME once, through the same launch path
// as tool sessions, and the probe reports OK with the status and sameOrigin true; a missing page is HTTP_STATUS 404; a page that redirects to another origin is OK with sameOrigin
// false; the platform's own endpoint is BROWSER_BLOCKED before any browser starts. Every path closes the session and removes the profile folder. Skipped when Chromium is not
// installed unless AGENTPLATFORM_REQUIRE_LIVE=1.

using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.BrowserEngine.Infrastructure.Sessions;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>The probe over a real browser and the local test site.</summary>
[Collection("browser-live")]
public sealed class StartPageProbeLiveTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public StartPageProbeLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds a probe over the harness's real session service.</summary>
    private BrowserStartPageProbe ProbeOf(SessionHarness harness)
    {
        var registration = new BrowserEngineRegistration(_fixture.Engine!, harness.Options, _ => null, NullLogger<BrowserEngineRegistration>.Instance);
        var endpoints = new AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet(new[] { TestPolicy.BlockedEndpoint });
        return new BrowserStartPageProbe(harness.Service, registration, harness.Options, new BrowserEnvironment("Test"), endpoints, NullLogger<BrowserStartPageProbe>.Instance);
    }

    /// <summary>OK with the status and sameOrigin; 404 as HTTP_STATUS; a cross-origin redirect reports sameOrigin false; the platform endpoint is blocked; nothing is left open.</summary>
    [LiveFact]
    public async Task OpensTheStartPageOnce_AndClosesEveryPath()
    {
        await using var harness = _fixture.NewHarness();
        var probe = ProbeOf(harness);
        Task<BrowserStartPageResult> Run(string url) => probe.ProbeAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), url, CancellationToken.None);

        var ok = await Run("http://allowed.test:7801/");
        Assert.Equal(("OK", 200, true), (ok.Code, ok.HttpStatus, ok.SameOrigin));

        var missing = await Run("http://allowed.test:7801/no-such-page");
        Assert.Equal(("HTTP_STATUS", 404), (missing.Code, missing.HttpStatus));

        var moved = await Run("http://allowed.test:7801/login-redirect");
        Assert.Equal(("OK", false), (moved.Code, moved.SameOrigin));

        var blocked = await Run("http://" + TestPolicy.BlockedEndpoint + "/");
        Assert.Equal("BROWSER_BLOCKED", blocked.Code);

        Assert.Equal(0, harness.Registry.Count);
        Assert.False(Directory.Exists(harness.WorkRoot) && Directory.EnumerateDirectories(harness.WorkRoot).Any(), "a profile folder was left behind");
        Assert.Equal(3, harness.Audit.Names.Count(n => n == "closed"));
    }
}
